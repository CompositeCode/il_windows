using System.Globalization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Drafts and scheduled messages (spec §6.5).</summary>
public sealed class DraftsClient(ApiClient api)
{
    private static string D(string id) => "/v1/me/drafts/" + Uri.EscapeDataString(id);

    public Task<Page<Message>> GetDraftsAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>("/v1/me/drafts", page, null, ct);

    /// <summary>Creates a draft from the composer's fields (<c>scheduled_at</c> and <c>draft_id</c> are ignored).</summary>
    public Task<Message> CreateAsync(ComposeRequest draft, CancellationToken ct = default) =>
        api.PostAsync<Message>("/v1/me/drafts", new ComposeRequest
        {
            Content = draft.Content,
            Tags = draft.Tags,
            Visibility = draft.Visibility,
            ContentWarning = draft.ContentWarning,
            Kind = draft.Kind,
            ParentId = draft.ParentId,
            SubjectId = draft.SubjectId,
            MediaIds = draft.MediaIds,
            Syndication = draft.Syndication,
            LinkPreview = draft.LinkPreview,
        }, null, ct);

    /// <summary>Updates any subset of the draft's fields; null values are sent as explicit nulls.</summary>
    public Task<Message> UpdateAsync(string id, IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<Message>(D(id), changes, null, ct);

    public Task DeleteAsync(string id, CancellationToken ct = default) => api.DeleteAsync(D(id), null, ct);

    /// <summary>Publishes the draft now, or schedules it when <paramref name="scheduledAt"/> is set.</summary>
    public Task<Message> PublishAsync(string id, DateTimeOffset? scheduledAt = null, CancellationToken ct = default) =>
        api.PostAsync<Message>(D(id) + "/publish", new Dictionary<string, object?>
        {
            ["scheduled_at"] = scheduledAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        }, null, ct);

    /// <summary>Scheduled messages, optionally between two instants.</summary>
    public Task<Page<Message>> GetScheduledAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>("/v1/me/scheduled", page, RequestOptions.WithQuery(
            ("from", from?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            ("to", to?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))), ct);
}
