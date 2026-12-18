using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Messages (spec §6): compose, read, edit, delete, threads, digs, pushes, bookmarks, reports,
/// cross-post status and refreshes. Timeline, drafts and tags have their own clients.
/// </summary>
public sealed class MessagesClient(ApiClient api)
{
    private static string M(string id) => "/v1/messages/" + Uri.EscapeDataString(id);

    // ── Compose ──

    /// <summary>
    /// <c>POST /v1/messages</c>. The idempotency key is required and must be reused when the same
    /// action is retried; a replay answers with <c>Idempotent-Replayed: true</c>. While the first
    /// attempt is still running the server answers <c>409 idempotency_in_progress</c>, which this
    /// waits out and retries with the same key.
    /// </summary>
    public async Task<ApiResponse<ComposedMessage>> ComposeAsync(ComposeRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        var options = new RequestOptions { IdempotencyKey = idempotencyKey };
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await api.SendAsync<ComposedMessage>(HttpMethod.Post, "/v1/messages", request, options, ct).ConfigureAwait(false);
            }
            catch (ApiException e) when (e.Is(ErrorCodes.IdempotencyInProgress) && attempt < 4)
            {
                await Task.Delay(e.RetryAfter ?? TimeSpan.FromMilliseconds(500 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>How the text splits into a thread on each cross-post target (<c>POST /v1/messages:split-preview</c>).</summary>
    public Task<SplitPreview> SplitPreviewAsync(string content, IEnumerable<string> accountIds, IEnumerable<string>? platforms = null, CancellationToken ct = default) =>
        api.PostAsync<SplitPreview>("/v1/messages:split-preview", new
        {
            content,
            account_ids = accountIds.ToList(),
            platforms = (platforms ?? []).ToList(),
        }, null, ct);

    // ── Read, edit, delete ──

    /// <summary>The message and its <c>ETag</c>, which an edit sends back as <c>If-Match</c>.</summary>
    public Task<ApiResponse<Message>> GetAsync(string id, bool renderHtml = false, CancellationToken ct = default) =>
        api.SendAsync<Message>(HttpMethod.Get, M(id), null, renderHtml ? RequestOptions.WithQuery(("render", "html")) : null, ct);

    /// <summary>
    /// <c>PATCH /v1/messages/{id}</c> with any subset of <c>content</c>, <c>content_warning</c>,
    /// <c>visibility</c>, <c>tags</c>, <c>scheduled_at</c>, <c>syndicate_edit</c>, <c>syndication</c>.
    /// Null values are sent as explicit nulls. A stale <paramref name="etag"/> is <c>409 version_conflict</c>.
    /// </summary>
    public Task<ApiResponse<Message>> EditAsync(string id, IReadOnlyDictionary<string, object?> changes, string? etag, CancellationToken ct = default) =>
        api.SendAsync<Message>(HttpMethod.Patch, M(id), changes, new RequestOptions { IfMatch = etag }, ct);

    /// <summary>Deletes the message; copies on other networks are always deleted too.</summary>
    public Task DeleteAsync(string id, CancellationToken ct = default) => api.DeleteAsync(M(id), null, ct);

    public Task<MessageEdits> GetEditsAsync(string id, CancellationToken ct = default) =>
        api.GetAsync<MessageEdits>(M(id) + "/edits", null, ct);

    // ── Threads ──

    public Task<InterlinedList.Core.Models.Thread> GetThreadAsync(string id, CancellationToken ct = default) =>
        api.GetAsync<InterlinedList.Core.Models.Thread>(M(id) + "/thread", null, ct);

    public Task<Page<Message>> GetRepliesAsync(string id, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>(M(id) + "/replies", page, null, ct);

    // ── Digs, pushes, bookmarks ──

    public Task<DigState> DigAsync(string id, CancellationToken ct = default) =>
        api.PutAsync<DigState>(M(id) + "/dig", null, null, ct);

    public async Task<DigState> UndigAsync(string id, CancellationToken ct = default) =>
        (await api.SendAsync<DigState>(HttpMethod.Delete, M(id) + "/dig", null, null, ct).ConfigureAwait(false)).Value;

    /// <summary>"Who dug": the people who dug the author's message.</summary>
    public Task<Page<UserMini>> GetDiggersAsync(string id, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<UserMini>(M(id) + "/diggers", page, null, ct);

    /// <summary>Pushes (boosts) a public message. Without explicit targets, default accounts boost remote copies.</summary>
    public Task<JsonElement> PushAsync(string id, IEnumerable<CrossPostTarget>? targets = null, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>(M(id) + "/push",
            targets is null ? new { } : new { syndication = new { targets = targets.ToList() } }, null, ct);

    public Task UnpushAsync(string id, CancellationToken ct = default) => api.DeleteAsync(M(id) + "/push", null, ct);

    public Task BookmarkAsync(string messageId, CancellationToken ct = default) =>
        api.PutAsync<JsonElement>("/v1/me/bookmarks/" + Uri.EscapeDataString(messageId), new { }, null, ct);

    public Task UnbookmarkAsync(string messageId, CancellationToken ct = default) =>
        api.DeleteAsync("/v1/me/bookmarks/" + Uri.EscapeDataString(messageId), null, ct);

    public Task<Page<Message>> GetBookmarksAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>("/v1/me/bookmarks", page, null, ct);

    // ── Report ──

    /// <summary>Reports someone else's message. Re-reporting updates the existing report.</summary>
    public Task<ReportFiled> ReportAsync(string id, string reason, string? detail, CancellationToken ct = default) =>
        api.PostAsync<ReportFiled>(M(id) + "/report", new Dictionary<string, object?>
        {
            ["reason"] = reason,
            ["detail"] = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim(),
        }, null, ct);

    // ── Scheduled ──

    public Task<Message> PublishNowAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<Message>(M(id) + "/publish-now", null, null, ct);

    /// <summary>Moves a scheduled message back to drafts.</summary>
    public Task<Message> UnscheduleAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<Message>(M(id) + "/unschedule", null, null, ct);

    // ── Mine ──

    public Task<Page<Message>> GetMyMessagesAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>("/v1/me/messages", page, null, ct);

    public Task<Engagement> GetEngagementAsync(string window = "week", CancellationToken ct = default) =>
        api.GetAsync<Engagement>("/v1/me/engagement", RequestOptions.WithQuery(("window", window)), ct);

    // ── Cross-posting ──

    /// <summary>Connected accounts the composer can cross-post to (<c>GET /v1/integrations</c>).</summary>
    public async Task<List<Integration>> GetCrossPostAccountsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<Integration>>("/v1/integrations", null, ct).ConfigureAwait(false)).Data;

    public async Task<List<SyndicationJob>> GetSyndicationAsync(string id, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<SyndicationJob>>(M(id) + "/syndication", null, ct).ConfigureAwait(false)).Data;

    public Task<JsonElement> RetrySyndicationAsync(string id, string jobId, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>(M(id) + "/syndication/" + Uri.EscapeDataString(jobId) + "/retry", null, null, ct);

    /// <summary>Dismisses one failed cross-post job.</summary>
    public Task DismissSyndicationAsync(string id, string jobId, CancellationToken ct = default) =>
        api.DeleteAsync(M(id) + "/syndication/" + Uri.EscapeDataString(jobId), null, ct);

    public Task<SyndicationFailures> GetSyndicationFailuresAsync(int days = 7, CancellationToken ct = default) =>
        api.GetAsync<SyndicationFailures>("/v1/me/syndication/failures", RequestOptions.WithQuery(("days", days)), ct);

    public async Task<List<FailedDelete>> GetFailedDeletesAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<FailedDelete>>("/v1/me/syndication/failed-deletes", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Asks for fresh engagement counts from the copies (at most every 10 minutes).</summary>
    public Task<ExternalCountsRefresh> RefreshExternalCountsAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<ExternalCountsRefresh>(M(id) + "/external-counts/refresh", null, null, ct);

    /// <summary>Re-fetches the message's link cards (at most every 5 minutes).</summary>
    public Task<JsonElement> RefreshLinkPreviewsAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>(M(id) + "/link-previews/refresh", null, null, ct);

    // ── Composer helpers ──

    /// <summary>
    /// A link preview card: ready (<c>200</c>), or <c>pending</c> (<c>202</c>) until
    /// <c>link_preview.ready</c> arrives on the user channel.
    /// </summary>
    public async Task<LinkPreview> GetLinkPreviewAsync(string url, CancellationToken ct = default) =>
        (await api.SendAsync<LinkPreview>(HttpMethod.Get, "/v1/link-previews", null, RequestOptions.WithQuery(("url", url)), ct).ConfigureAwait(false)).Value;

    /// <summary>People for <c>@</c> autocomplete (<c>GET /v1/search?type=people</c>).</summary>
    public async Task<List<UserMini>> SearchPeopleAsync(string query, int limit = 8, CancellationToken ct = default) =>
        (await api.GetAsync<Page<UserMini>>("/v1/search",
            RequestOptions.WithQuery(("type", "people"), ("q", query), ("limit", limit)), ct).ConfigureAwait(false)).Data;
}

/// <summary>One cross-post destination: a connected account and, for LinkedIn pages, the page.</summary>
public sealed record CrossPostTarget(
    [property: JsonPropertyName("account_id")] string AccountId,
    [property: JsonPropertyName("target_ref")] string? TargetRef = null);

public sealed class CrossPostPlan
{
    [JsonPropertyName("targets")]
    public List<CrossPostTarget> Targets { get; set; } = new();

    [JsonPropertyName("linkedin_link_as_first_comment")]
    public bool LinkedinLinkAsFirstComment { get; set; }
}

/// <summary>The body of <c>POST /v1/messages</c> and <c>POST /v1/me/drafts</c>. Null fields are left out.</summary>
public sealed class ComposeRequest
{
    [JsonPropertyName("content")] public string Content { get; set; } = "";
    [JsonPropertyName("tags")] public List<string>? Tags { get; set; }
    [JsonPropertyName("visibility")] public string Visibility { get; set; } = "public";
    [JsonPropertyName("content_warning")] public string? ContentWarning { get; set; }
    /// <summary><c>post</c>, <c>reply</c> or <c>quote</c>.</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "post";
    [JsonPropertyName("parent_id")] public string? ParentId { get; set; }
    [JsonPropertyName("subject_id")] public string? SubjectId { get; set; }
    [JsonPropertyName("media_ids")] public List<string>? MediaIds { get; set; }
    /// <summary>Compose only; drafts are published with a time instead.</summary>
    [JsonPropertyName("scheduled_at")] public DateTimeOffset? ScheduledAt { get; set; }
    [JsonPropertyName("syndication")] public CrossPostPlan? Syndication { get; set; }
    /// <summary>Compose only: publishes (consumes) this draft.</summary>
    [JsonPropertyName("draft_id")] public string? DraftId { get; set; }
    [JsonPropertyName("link_preview")] public bool? LinkPreview { get; set; }
}
