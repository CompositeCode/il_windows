using System.Text;
using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Documents, document folders, versions, comments, templates, export, sync, live
/// collaboration (<c>/state</c>, <c>/updates</c>) and blog publishing (spec §7, Appendix A).
/// </summary>
public sealed class DocumentsClient(ApiClient api)
{
    private static string Doc(string id) => $"/v1/documents/{Uri.EscapeDataString(id)}";

    // ── Lists, tree, templates ──

    /// <summary>One page of <c>GET /v1/documents</c> (newest-updated first; templates excluded).</summary>
    public Task<Page<DocumentMeta>> ListAsync(string scope = DocumentScopes.Mine, string? folderId = null, string? query = null,
        PageRequest? page = null, CancellationToken ct = default)
    {
        var options = RequestOptions.WithQuery(("scope", scope), ("folder_id", folderId),
            ("q", string.IsNullOrWhiteSpace(query) ? null : query.Trim()));
        return api.GetPageAsync<DocumentMeta>("/v1/documents", page, options, ct);
    }

    public Task<DocumentTree> GetTreeAsync(CancellationToken ct = default) =>
        api.GetAsync<DocumentTree>("/v1/documents/tree", null, ct);

    public async Task<IReadOnlyList<DocumentMeta>> GetTemplatesAsync(CancellationToken ct = default) =>
        (await api.GetAsync<Page<DocumentMeta>>("/v1/documents/templates", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Adds any missing default template (Recipe, Meeting Notes, …) to <c>_templates</c>.</summary>
    public Task<DocTemplatesSeeded> SeedDefaultTemplatesAsync(CancellationToken ct = default) =>
        api.PostAsync<DocTemplatesSeeded>("/v1/documents/templates/seed-defaults", new { },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    // ── Create, read, change ──

    public async Task<Document> CreateAsync(string title, string? folderId = null, string? visibility = null,
        string? markdown = null, string? idempotencyKey = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["title"] = title, ["folder_id"] = folderId };
        if (visibility is not null) body["visibility"] = visibility;
        if (markdown is not null) body["markdown"] = markdown;
        return await api.PostAsync<Document>("/v1/documents", body,
            new RequestOptions { IdempotencyKey = idempotencyKey ?? IdempotencyKey.New() }, ct).ConfigureAwait(false);
    }

    public Task<Document> CreateFromTemplateAsync(string templateId, string? title = null, string? folderId = null,
        string? visibility = null, string? idempotencyKey = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["template_id"] = templateId, ["folder_id"] = folderId };
        if (!string.IsNullOrWhiteSpace(title)) body["title"] = title;
        if (visibility is not null) body["visibility"] = visibility;
        return api.PostAsync<Document>("/v1/documents/from-template", body,
            new RequestOptions { IdempotencyKey = idempotencyKey ?? IdempotencyKey.New() }, ct);
    }

    /// <summary>The document with its live Markdown; the ETag version is the <c>If-Match</c> for content writes.</summary>
    public async Task<DocumentContent> GetAsync(string id, CancellationToken ct = default)
    {
        var response = await api.SendAsync<GetDocumentsIdResponse>(HttpMethod.Get, Doc(id), null, null, ct).ConfigureAwait(false);
        var version = long.TryParse(response.Version, out var v) ? v : response.Value.Version;
        return new DocumentContent(response.Value, version);
    }

    /// <summary>Changes metadata. Only the keys given are sent; a null <c>folder_id</c> moves to the root.</summary>
    public Task<DocumentMeta> PatchAsync(string id, IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<DocumentMeta>(Doc(id), changes, null, ct);

    public Task<DocumentMeta> RenameAsync(string id, string title, CancellationToken ct = default) =>
        PatchAsync(id, new Dictionary<string, object?> { ["title"] = title }, ct);

    public Task<DocumentMeta> MoveAsync(string id, string? folderId, CancellationToken ct = default) =>
        PatchAsync(id, new Dictionary<string, object?> { ["folder_id"] = folderId }, ct);

    public Task<DocumentMeta> SetVisibilityAsync(string id, string visibility, CancellationToken ct = default) =>
        PatchAsync(id, new Dictionary<string, object?> { ["visibility"] = visibility }, ct);

    public Task<DocumentMeta> SetSlugAsync(string id, string? slug, CancellationToken ct = default) =>
        PatchAsync(id, new Dictionary<string, object?> { ["slug"] = slug }, ct);

    /// <summary>Moves the document to the trash (owner only).</summary>
    public Task DeleteAsync(string id, CancellationToken ct = default) => api.DeleteAsync(Doc(id), null, ct);

    public Task<DocumentMeta> RestoreAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<DocumentMeta>($"{Doc(id)}/restore", new { }, null, ct);

    /// <summary>
    /// Replaces the content with Markdown. <paramref name="version"/> is the document version
    /// (never the <c>/state</c> watermark); <c>null</c> sends <c>If-Match: *</c> to overwrite on purpose.
    /// </summary>
    public async Task<DocumentContent> PutContentAsync(string id, string markdown, long? version, CancellationToken ct = default)
    {
        var options = new RequestOptions { IfMatch = version is { } v ? ETagValue.Weak(v.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "*" };
        var response = await api.SendAsync<Document>(HttpMethod.Put, $"{Doc(id)}/content", new { markdown }, options, ct).ConfigureAwait(false);
        var newVersion = long.TryParse(response.Version, out var parsed) ? parsed : response.Value.Version;
        var doc = IlJson.Deserialize<GetDocumentsIdResponse>(IlJson.Serialize(response.Value))!;
        doc.Markdown = markdown;
        doc.Version = newVersion;
        return new DocumentContent(doc, newVersion);
    }

    // ── Live collaboration ──

    /// <summary>The whole document as one Yjs v1 update, with its watermark.</summary>
    public async Task<DocumentState> GetStateAsync(string id, CancellationToken ct = default)
    {
        var response = await api.GetBytesAsync($"{Doc(id)}/state", null, ct).ConfigureAwait(false);
        var watermark = response.Headers.TryGetValue("X-Doc-Watermark", out var w) && !string.IsNullOrEmpty(w)
            ? w.Trim()
            : response.Version ?? "0";
        return new DocumentState(response.Value, watermark);
    }

    /// <summary>Sends one Yjs v1 update (≤ 256 KB). Safe to retry: applying an update twice is harmless.</summary>
    public async Task<DocUpdateAck> PostUpdateAsync(string id, byte[] update, CancellationToken ct = default) =>
        (await api.PostBytesAsync<DocUpdateAck>($"{Doc(id)}/updates", update, "application/octet-stream", null, ct).ConfigureAwait(false)).Value;

    /// <summary>The published document schema (<c>/v1/doc-schema.json</c>).</summary>
    public Task<DocSchemaDocument> GetSchemaAsync(CancellationToken ct = default) =>
        api.GetAsync<DocSchemaDocument>("/v1/doc-schema.json", null, ct);

    // ── Versions ──

    public async Task<IReadOnlyList<DocumentVersion>> ListVersionsAsync(string id, CancellationToken ct = default)
    {
        var all = new List<DocumentVersion>();
        await foreach (var v in api.PageAllAsync<DocumentVersion>($"{Doc(id)}/versions", null, 100, ct).ConfigureAwait(false)) all.Add(v);
        return all;
    }

    public Task<DocumentVersion> SaveVersionAsync(string id, string? label, CancellationToken ct = default) =>
        api.PostAsync<DocumentVersion>($"{Doc(id)}/versions", new Dictionary<string, object?> { ["label"] = string.IsNullOrWhiteSpace(label) ? null : label.Trim() }, null, ct);

    public Task<DocumentVersionWithMarkdown> GetVersionAsync(string id, string versionId, CancellationToken ct = default) =>
        api.GetAsync<DocumentVersionWithMarkdown>($"{Doc(id)}/versions/{Uri.EscapeDataString(versionId)}", null, ct);

    /// <summary>Restores a version; the server keeps the current content as a "Before restore" version.</summary>
    public Task<DocumentVersionRestored> RestoreVersionAsync(string id, string versionId, CancellationToken ct = default) =>
        api.PostAsync<DocumentVersionRestored>($"{Doc(id)}/versions/{Uri.EscapeDataString(versionId)}/restore", new { }, null, ct);

    // ── Comments ──

    public async Task<IReadOnlyList<DocComment>> ListCommentsAsync(string id, bool includeResolved, CancellationToken ct = default)
    {
        var all = new List<DocComment>();
        var options = RequestOptions.WithQuery(("include_resolved", includeResolved));
        await foreach (var c in api.PageAllAsync<DocComment>($"{Doc(id)}/comments", options, 100, ct).ConfigureAwait(false)) all.Add(c);
        return all;
    }

    /// <summary>A top-level comment carries <c>anchor: {quote}</c> (≤ 500 characters); replies have none.</summary>
    public Task<DocComment> AddCommentAsync(string id, string body, string? quote = null, string? parentId = null, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?> { ["body"] = body };
        if (parentId is not null) payload["parent_id"] = parentId;
        else if (!string.IsNullOrWhiteSpace(quote))
            payload["anchor"] = new Dictionary<string, object?> { ["quote"] = quote.Length > 500 ? quote[..500] : quote };
        return api.PostAsync<DocComment>($"{Doc(id)}/comments", payload,
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);
    }

    public Task<DocComment> EditCommentAsync(string id, string commentId, string body, CancellationToken ct = default) =>
        api.PatchAsync<DocComment>($"{Doc(id)}/comments/{Uri.EscapeDataString(commentId)}", new { body }, null, ct);

    public Task DeleteCommentAsync(string id, string commentId, CancellationToken ct = default) =>
        api.DeleteAsync($"{Doc(id)}/comments/{Uri.EscapeDataString(commentId)}", null, ct);

    /// <summary>Resolves (<c>true</c>) or reopens (<c>false</c>) a comment.</summary>
    public Task<DocCommentResolved> ResolveCommentAsync(string id, string commentId, bool resolved, CancellationToken ct = default) =>
        api.PostAsync<DocCommentResolved>($"{Doc(id)}/comments/{Uri.EscapeDataString(commentId)}/resolve", new { resolved }, null, ct);

    // ── Export ──

    /// <summary>
    /// <c>md</c> and <c>html</c> return the file; <c>pdf</c> queues a job (follow it with
    /// <see cref="JobsClient.WaitAsync"/>). <paramref name="inline"/> serves HTML inline.
    /// </summary>
    public async Task<DocumentExport> ExportAsync(string id, string format, bool inline = false, CancellationToken ct = default)
    {
        var options = RequestOptions.WithQuery(("format", format), ("inline", format == "html" && inline ? "true" : null));
        var response = await api.GetBytesAsync($"{Doc(id)}/export", options, ct).ConfigureAwait(false);
        if (response.Status == 202)
        {
            var queued = JsonSerializer.Deserialize<ExportQueued>(response.Value, IlJson.Options)!;
            return new DocumentExport(null, null, null, queued);
        }
        var contentType = response.Headers.TryGetValue("Content-Type", out var t) ? t : null;
        string? fileName = null;
        if (response.Headers.TryGetValue("Content-Disposition", out var cd) &&
            System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(cd, out var parsed))
            fileName = (parsed.FileNameStar ?? parsed.FileName)?.Trim('"');
        return new DocumentExport(response.Value, contentType, fileName, null);
    }

    /// <summary>The Markdown export as text.</summary>
    public async Task<string> ExportMarkdownAsync(string id, CancellationToken ct = default)
    {
        var export = await ExportAsync(id, "md", false, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(export.Content ?? []);
    }

    // ── Blog publishing (owner only) ──

    public Task<DocumentMeta> PublishAsync(string id, PublishRequest request, CancellationToken ct = default) =>
        api.PostAsync<DocumentMeta>($"{Doc(id)}/publish", request.ToBody(), null, ct);

    /// <summary>Back to draft; cancels a scheduled publish. The document stays (and keeps its visibility).</summary>
    public Task UnpublishAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"{Doc(id)}/publish", null, ct);

    /// <summary>Connected accounts that can carry a cross-posted announcement (<c>GET /v1/integrations</c>).</summary>
    public async Task<IReadOnlyList<Integration>> GetAnnouncementTargetsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<Integration>>("/v1/integrations", null, ct).ConfigureAwait(false)).Data
            .Where(i => i.Health is "ok" or "expiring_soon" && i.Platform != "github")
            .ToList();

    // ── Folders ──

    public async Task<IReadOnlyList<DocFolder>> ListFoldersAsync(CancellationToken ct = default) =>
        (await api.GetAsync<Page<DocFolder>>("/v1/doc-folders", null, ct).ConfigureAwait(false)).Data;

    public Task<DocFolder> CreateFolderAsync(string name, string? parentId = null, bool isTemplates = false, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["name"] = name, ["parent_id"] = parentId };
        if (isTemplates) body["is_templates"] = true;
        return api.PostAsync<DocFolder>("/v1/doc-folders", body, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);
    }

    public Task<DocFolder> RenameFolderAsync(string id, string name, CancellationToken ct = default) =>
        api.PatchAsync<DocFolder>($"/v1/doc-folders/{Uri.EscapeDataString(id)}", new Dictionary<string, object?> { ["name"] = name }, null, ct);

    /// <summary>Moves a folder; <c>null</c> is the root. Moving into itself or a subfolder → 422 (<c>cycle</c>).</summary>
    public Task<DocFolder> MoveFolderAsync(string id, string? parentId, CancellationToken ct = default) =>
        api.PatchAsync<DocFolder>($"/v1/doc-folders/{Uri.EscapeDataString(id)}", new Dictionary<string, object?> { ["parent_id"] = parentId }, null, ct);

    /// <summary>Deletes a folder; its documents and subfolders move to its parent.</summary>
    public Task DeleteFolderAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/doc-folders/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>A zip of the folder's Markdown: <c>202 {export_id}</c>, then <see cref="JobsClient"/>.</summary>
    public async Task<FolderExport> ExportFolderAsync(string id, string format = "md", CancellationToken ct = default) =>
        new(await api.PostAsync<ExportQueued>($"/v1/doc-folders/{Uri.EscapeDataString(id)}/export", new { format },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct).ConfigureAwait(false));

    // ── Sync (local cache, spec §5.6) ──

    /// <summary>Documents changed since <paramref name="since"/> (with Markdown); pass <c>next_since</c> back.</summary>
    public Task<DocumentSyncPage> GetChangesAsync(string? since, int limit = 100, CancellationToken ct = default) =>
        api.GetAsync<DocumentSyncPage>("/v1/documents/sync", RequestOptions.WithQuery(("since", since), ("limit", limit)), ct);

    /// <summary>
    /// Pushes Markdown documents in one call (207, one result per item). Never used for offline
    /// edits of live documents: those are Yjs updates (spec §5.6, gaps G38).
    /// </summary>
    public async Task<DocumentSyncResults> PushChangesAsync(IReadOnlyList<PostDocumentsSyncBodyDocumentsItem> documents, CancellationToken ct = default) =>
        (await api.SendAsync<DocumentSyncResults>(HttpMethod.Post, "/v1/documents/sync", new { documents },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct).ConfigureAwait(false)).Value;
}
