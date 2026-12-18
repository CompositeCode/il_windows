using System.Net;
using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Lists (spec §8): lists, organisation (folders, connections, templates), fields, rows and
/// views. Split across <c>ListsClient*.cs</c> by area.
/// </summary>
public sealed partial class ListsClient(ApiClient api)
{
    public const string DefaultExpand = "fields,views,owner,watching,breadcrumbs";

    // ── Lists ──

    public Task<Page<List>> GetListsAsync(ListsQuery query, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<List>("/v1/lists", page, RequestOptions.WithQuery(
            ("scope", query.Scope),
            ("folder_id", query.FolderId),
            ("q", string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim()),
            ("include", query.IncludeTotal ? "total" : null)), ct);

    /// <summary>Every list in a scope (walks the pages).</summary>
    public async Task<List<List>> GetAllListsAsync(ListsQuery query, CancellationToken ct = default)
    {
        var all = new List<List>();
        string? cursor = null;
        do
        {
            var page = await GetListsAsync(query, new PageRequest(100, cursor), ct).ConfigureAwait(false);
            all.AddRange(page.Data);
            cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        } while (cursor is not null);
        return all;
    }

    /// <summary>A list with its fields, views, owner, watching and breadcrumbs. The ETag is the schema version.</summary>
    public async Task<List> GetListAsync(string listId, string expand = DefaultExpand, CancellationToken ct = default) =>
        (await api.SendAsync<List>(HttpMethod.Get, $"/v1/lists/{listId}", null, RequestOptions.WithQuery(("expand", expand)), ct).ConfigureAwait(false)).Value;

    /// <summary>A public list by its <c>/@handle/lists/{slug}</c> address.</summary>
    public Task<List> GetListBySlugAsync(string handle, string slug, CancellationToken ct = default) =>
        api.GetAsync<List>($"/v1/users/{Uri.EscapeDataString(handle.TrimStart('@'))}/lists/{Uri.EscapeDataString(slug)}", null, ct);

    /// <summary>Creates a list. Free accounts get <c>403 plan_required</c>/<c>limit_reached</c> at their limit.</summary>
    public Task<List> CreateListAsync(ListCreateRequest request, CancellationToken ct = default) =>
        api.PostAsync<List>("/v1/lists", request, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>
    /// Changes title, description, folder_id, parent_list_id or visibility (only the keys given;
    /// a null value clears). <c>collaborative</c>/<c>searchable_rows</c> are stored but have no effect.
    /// </summary>
    public Task<List> UpdateListAsync(string listId, IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<List>($"/v1/lists/{listId}", changes, null, ct);

    /// <summary>Soft-deletes (restorable for 30 days from the Deleted filter).</summary>
    public Task DeleteListAsync(string listId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}", null, ct);

    public Task<List> RestoreListAsync(string listId, CancellationToken ct = default) =>
        api.PostAsync<List>($"/v1/lists/{listId}/restore", new { }, null, ct);

    public Task<List> DuplicateListAsync(string listId, string? title, bool includeRows, CancellationToken ct = default) =>
        api.PostAsync<List>($"/v1/lists/{listId}/duplicate", new { title, include_rows = includeRows },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>Gives the list to someone else; the previous owner keeps manager.</summary>
    public Task<List> TransferListAsync(string listId, string? handle, string? toUserId = null, CancellationToken ct = default) =>
        api.PostAsync<List>($"/v1/lists/{listId}/transfer", new { handle = handle?.TrimStart('@'), to_user_id = toUserId }, null, ct);

    /// <summary>Saves the fields and (optionally) up to 10 sample rows as a template.</summary>
    public Task<ListTemplate> SaveAsTemplateAsync(string listId, string name, bool includeRows, CancellationToken ct = default) =>
        api.PostAsync<ListTemplate>($"/v1/lists/{listId}/save-as-template", new { name, include_rows = includeRows }, null, ct);

    /// <summary>Lists, parent/child links, connections and link-to-row references, for the entity diagram.</summary>
    public Task<ListGraph> GetGraphAsync(CancellationToken ct = default) =>
        api.GetAsync<ListGraph>("/v1/lists/graph", null, ct);

    public Task<ContributorsResponse> GetContributorsAsync(string listId, CancellationToken ct = default) =>
        api.GetAsync<ContributorsResponse>($"/v1/lists/{listId}/contributors", null, ct);

    /// <summary><c>mode</c>: <c>digest</c> or <c>immediate</c>.</summary>
    public Task<WatchState> WatchAsync(string listId, string mode = "immediate", CancellationToken ct = default) =>
        api.PutAsync<WatchState>($"/v1/lists/{listId}/watch", new { mode }, null, ct);

    public Task UnwatchAsync(string listId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}/watch", null, ct);

    /// <summary>RSS for a public list.</summary>
    public Task<string> GetRssAsync(string listId, CancellationToken ct = default) =>
        api.GetAsync<string>($"/v1/lists/{listId}/rss", null, ct);

    public Uri RssUrl(string listId) => new(api.Options.BaseUrl, $"/v1/lists/{listId}/rss");

    /// <summary>
    /// Exports as <c>csv</c>, <c>json</c> or <c>md</c>. Small lists come back inline; large ones
    /// answer 202 with an export id to track with <see cref="JobsClient.GetExportAsync"/>.
    /// </summary>
    public async Task<ListExportResult> ExportAsync(string listId, string format, CancellationToken ct = default)
    {
        var response = await api.SendAsync<string>(HttpMethod.Get, $"/v1/lists/{listId}/export", null,
            RequestOptions.WithQuery(("format", format)), ct).ConfigureAwait(false);
        if (response.Status == (int)HttpStatusCode.Accepted)
        {
            using var doc = JsonDocument.Parse(response.Value);
            return new ListExportResult(null, null, doc.RootElement.GetProperty("export_id").GetString());
        }
        return new ListExportResult(response.Value, response.Headers.GetValueOrDefault("Content-Type"), null);
    }

    /// <summary>
    /// Imports an uploaded CSV/TSV (<c>purpose: import</c>) into this list with a column mapping
    /// (CSV header → field key). All rows are validated first; all or nothing. Use this, not
    /// <c>POST /v1/imports</c>, for existing lists (mapping is honoured; works on shared lists).
    /// </summary>
    public Task<ListImportStarted> ImportIntoAsync(string listId, string mediaId, IReadOnlyDictionary<string, string>? mapping, CancellationToken ct = default) =>
        api.PostAsync<ListImportStarted>($"/v1/lists/{listId}/import", new { media_id = mediaId, mapping },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>GitHub-backed lists: refresh from GitHub; the result arrives as <c>list.synced</c> / <c>list.sync_failed</c>.</summary>
    public Task<ListSyncStarted> SyncAsync(string listId, CancellationToken ct = default) =>
        api.PostAsync<ListSyncStarted>($"/v1/lists/{listId}/sync", new { }, null, ct);

    // ── Folders ──

    public Task<DataList<ListFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        api.GetAsync<DataList<ListFolder>>("/v1/list-folders", null, ct);

    /// <summary>Names are ≤ 80 characters and unique within the parent (<c>409 folder_exists</c>).</summary>
    public Task<ListFolder> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default) =>
        api.PostAsync<ListFolder>("/v1/list-folders", new Dictionary<string, object?> { ["name"] = name, ["parent_id"] = parentId }, null, ct);

    public Task<ListFolder> RenameFolderAsync(string folderId, string name, CancellationToken ct = default) =>
        api.PatchAsync<ListFolder>($"/v1/list-folders/{folderId}", new { name }, null, ct);

    /// <summary>Moves a folder under another (null = top level).</summary>
    public Task<ListFolder> MoveFolderAsync(string folderId, string? parentId, CancellationToken ct = default) =>
        api.PatchAsync<ListFolder>($"/v1/list-folders/{folderId}", new Dictionary<string, object?> { ["parent_id"] = parentId }, null, ct);

    /// <summary><c>keepContents</c>: move lists and subfolders to the parent (<c>contents=keep</c>), else delete them.</summary>
    public Task DeleteFolderAsync(string folderId, bool keepContents, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/list-folders/{folderId}", RequestOptions.WithQuery(("contents", keepContents ? "keep" : "delete")), ct);

    public Task<WatchState> WatchFolderAsync(string folderId, string mode = "immediate", CancellationToken ct = default) =>
        api.PutAsync<WatchState>($"/v1/list-folders/{folderId}/watch", new { mode }, null, ct);

    public Task UnwatchFolderAsync(string folderId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/list-folders/{folderId}/watch", null, ct);

    // ── Connections ──

    public Task<DataList<ListConnection>> GetConnectionsAsync(string? listId = null, CancellationToken ct = default) =>
        api.GetAsync<DataList<ListConnection>>("/v1/list-connections", RequestOptions.WithQuery(("list_id", listId)), ct);

    public Task<ListConnection> ConnectAsync(string fromListId, string toListId, string? label, CancellationToken ct = default) =>
        api.PostAsync<ListConnection>("/v1/list-connections", new { from_list_id = fromListId, to_list_id = toListId, label }, null, ct);

    public Task DisconnectAsync(string connectionId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/list-connections/{connectionId}", null, ct);

    // ── Templates ──

    /// <summary>Built-in, global and my templates.</summary>
    public Task<DataList<ListTemplate>> GetTemplatesAsync(CancellationToken ct = default) =>
        api.GetAsync<DataList<ListTemplate>>("/v1/list-templates", null, ct);

    public Task<ListTemplate> CreateTemplateAsync(string name, string? description, IReadOnlyList<Field> fields,
        IReadOnlyList<Dictionary<string, JsonElement>>? sampleRows = null, CancellationToken ct = default) =>
        api.PostAsync<ListTemplate>("/v1/list-templates", new { name, description, fields, sample_rows = sampleRows }, null, ct);

    // ── Helpers ──

    /// <summary>The <c>details.rows[]</c> of a rejected batch/import, if any.</summary>
    public static IReadOnlyList<RowBatchError> BatchErrors(ApiException e)
    {
        if (e.Details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            return rows.Deserialize<List<RowBatchError>>(IlJson.Options) ?? [];
        return [];
    }
}
