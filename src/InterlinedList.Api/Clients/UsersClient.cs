using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Profiles, the follow graph, follow requests, blocks, mutes and user reports (spec §13).</summary>
public sealed class UsersClient(ApiClient api)
{
    public static readonly IReadOnlyList<string> ReportReasons = ["spam", "harassment", "misinformation", "inappropriate", "illegal", "other"];

    // ── Profiles ──

    public Task<Profile> GetProfileAsync(string idOrHandle, CancellationToken ct = default) =>
        api.GetAsync<Profile>($"/v1/users/{Esc(idOrHandle.TrimStart('@'))}", null, ct);

    /// <summary>A person's messages; <paramref name="kind"/> is <c>posts</c>, <c>replies</c>, <c>media</c> or <c>dug</c>.</summary>
    public Task<Page<Message>> GetMessagesAsync(string userId, string kind = "posts", PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>($"/v1/users/{Esc(userId)}/messages", page, RequestOptions.WithQuery(("kind", kind)), ct);

    public Task<Page<List>> GetListsAsync(string userId, string? tag = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<List>($"/v1/users/{Esc(userId)}/lists", page, RequestOptions.WithQuery(("tag", tag)), ct);

    public Task<Page<DocumentMeta>> GetDocumentsAsync(string userId, string? tag = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<DocumentMeta>($"/v1/users/{Esc(userId)}/documents", page, RequestOptions.WithQuery(("tag", tag)), ct);

    public Task<Page<GraphEntry>> GetFollowersAsync(string userId, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<GraphEntry>($"/v1/users/{Esc(userId)}/followers", page, null, ct);

    public Task<Page<GraphEntry>> GetFollowingAsync(string userId, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<GraphEntry>($"/v1/users/{Esc(userId)}/following", page, null, ct);

    public Task<Page<GraphEntry>> GetMutualsAsync(string userId, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<GraphEntry>($"/v1/users/{Esc(userId)}/mutuals", page, null, ct);

    /// <summary>Who to follow.</summary>
    public Task<DataList<Profile>> GetSuggestionsAsync(int limit = 10, CancellationToken ct = default) =>
        api.GetAsync<DataList<Profile>>("/v1/users/suggestions", RequestOptions.WithQuery(("limit", limit)), ct);

    // ── Following ──

    /// <summary>Follows; a private account answers <c>pending</c> until they approve.</summary>
    public Task<FollowStatus> FollowAsync(string userId, CancellationToken ct = default) =>
        api.PostAsync<FollowStatus>($"/v1/users/{Esc(userId)}/follow", null, null, ct);

    /// <summary>Unfollows, or withdraws a pending request.</summary>
    public Task UnfollowAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/users/{Esc(userId)}/follow", null, ct);

    /// <summary>Follow requests; <paramref name="direction"/> is <c>incoming</c> or <c>outgoing</c>.</summary>
    public Task<Page<Profile>> GetFollowRequestsAsync(string direction = "incoming", PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Profile>("/v1/me/follow-requests", page, RequestOptions.WithQuery(("direction", direction)), ct);

    public Task<FollowRequestCounts> GetFollowRequestCountsAsync(CancellationToken ct = default) =>
        api.GetAsync<FollowRequestCounts>("/v1/me/follow-requests/count", null, ct);

    public Task ApproveFollowRequestAsync(string requesterId, CancellationToken ct = default) =>
        api.PostAsync<System.Text.Json.JsonElement>($"/v1/me/follow-requests/{Esc(requesterId)}/approve", null, null, ct);

    public Task RejectFollowRequestAsync(string requesterId, CancellationToken ct = default) =>
        api.PostAsync<System.Text.Json.JsonElement>($"/v1/me/follow-requests/{Esc(requesterId)}/reject", null, null, ct);

    /// <summary>Removes someone who follows me.</summary>
    public Task RemoveFollowerAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/followers/{Esc(userId)}", null, ct);

    // ── Safety ──

    public Task BlockAsync(string userId, CancellationToken ct = default) =>
        api.PutAsync<System.Text.Json.JsonElement>($"/v1/me/blocks/{Esc(userId)}", null, null, ct);

    public Task UnblockAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/blocks/{Esc(userId)}", null, ct);

    /// <summary>Mutes, until a time or (null) indefinitely.</summary>
    public Task MuteAsync(string userId, DateTimeOffset? until = null, CancellationToken ct = default) =>
        api.PutAsync<System.Text.Json.JsonElement>($"/v1/me/mutes/{Esc(userId)}",
            new Dictionary<string, object?> { ["until"] = until?.ToUniversalTime().ToString("O") }, null, ct);

    public Task UnmuteAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/mutes/{Esc(userId)}", null, ct);

    public Task<Page<Profile>> GetBlocksAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Profile>("/v1/me/blocks", page, null, ct);

    public Task<Page<MutedProfile>> GetMutesAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<MutedProfile>("/v1/me/mutes", page, null, ct);

    /// <summary>Reports a person. <paramref name="reason"/> is one of <see cref="ReportReasons"/>.</summary>
    public Task<UserReportFiled> ReportAsync(string userId, string reason, string? detail = null, CancellationToken ct = default) =>
        api.PostAsync<UserReportFiled>($"/v1/users/{Esc(userId)}/report",
            new Dictionary<string, object?> { ["reason"] = reason, ["detail"] = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim() },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    private static string Esc(string s) => Uri.EscapeDataString(s);
}
