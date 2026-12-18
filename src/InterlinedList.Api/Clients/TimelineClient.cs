using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Home timeline (spec §6.1): keyset-paged tabs and the "N new messages" check.</summary>
public sealed class TimelineClient(ApiClient api)
{
    /// <summary>Tabs in the order the app shows them.</summary>
    public static IReadOnlyList<string> Tabs { get; } = ["following", "everything", "mine", "followers"];

    public Task<Page<Message>> GetAsync(string tab, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>("/v1/timeline", page, RequestOptions.WithQuery(("tab", tab)), ct);

    /// <summary>How many messages arrived after <paramref name="sinceId"/> (capped at 100).</summary>
    public Task<TimelineUpdates> GetUpdatesAsync(string sinceId, string? tab = null, CancellationToken ct = default) =>
        api.GetAsync<TimelineUpdates>("/v1/timeline/updates", RequestOptions.WithQuery(("since", sinceId), ("tab", tab)), ct);
}
