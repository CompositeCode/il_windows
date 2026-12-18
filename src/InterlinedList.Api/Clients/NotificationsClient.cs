using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>The notifications inbox (spec §13).</summary>
public sealed class NotificationsClient(ApiClient api)
{
    /// <summary>One page of the inbox. <paramref name="state"/> is <c>unread</c>, <c>read</c> or <c>archived</c> (null: unread and read).</summary>
    public Task<Page<Notification>> ListAsync(string? state = null, string? category = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Notification>("/v1/notifications", page, RequestOptions.WithQuery(("state", state), ("category", category)), ct);

    public Task<NotificationUnreadCount> GetUnreadCountAsync(CancellationToken ct = default) =>
        api.GetAsync<NotificationUnreadCount>("/v1/notifications/unread-count", null, ct);

    /// <summary>Marks one notification <c>read</c>, <c>unread</c> or <c>archived</c>.</summary>
    public Task<Notification> SetStateAsync(string id, string state, CancellationToken ct = default) =>
        api.PatchAsync<Notification>($"/v1/notifications/{Uri.EscapeDataString(id)}", new { state }, null, ct);

    /// <summary>Marks the given notifications read; with no ids, everything (created before <paramref name="before"/> when set).</summary>
    public Task<NotificationsMarkedRead> MarkReadAsync(IReadOnlyList<string>? ids = null, DateTimeOffset? before = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>();
        if (ids is { Count: > 0 }) body["ids"] = ids.Take(100).ToList();
        if (before is { } b) body["before"] = b.ToUniversalTime().ToString("O");
        return api.PostAsync<NotificationsMarkedRead>("/v1/notifications/mark-read", body, null, ct);
    }
}
