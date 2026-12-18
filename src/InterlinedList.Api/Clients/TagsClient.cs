using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Hashtags (spec §6.1): trending, autocomplete, tag pages and followed tags.</summary>
public sealed class TagsClient(ApiClient api)
{
    private static string T(string tag) => Uri.EscapeDataString(Normalize(tag));

    /// <summary>Tags are case-insensitive and written without the <c>#</c>.</summary>
    public static string Normalize(string tag) => tag.Trim().TrimStart('#').ToLowerInvariant();

    public Task<TrendingTags> GetTrendingAsync(string window = "day", int limit = 10, CancellationToken ct = default) =>
        api.GetAsync<TrendingTags>("/v1/tags/trending", RequestOptions.WithQuery(("window", window), ("limit", limit)), ct);

    public async Task<List<TagSuggestion>> AutocompleteAsync(string query, int limit = 8, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<TagSuggestion>>("/v1/tags/autocomplete",
            RequestOptions.WithQuery(("q", Normalize(query)), ("limit", limit)), ct).ConfigureAwait(false)).Data;

    public Task<Page<Message>> GetMessagesAsync(string tag, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Message>($"/v1/tags/{T(tag)}/messages", page, null, ct);

    public Task FollowAsync(string tag, CancellationToken ct = default) =>
        api.PutAsync<System.Text.Json.JsonElement>($"/v1/me/tag-follows/{T(tag)}", null, null, ct);

    public Task UnfollowAsync(string tag, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/tag-follows/{T(tag)}", null, ct);

    public async Task<List<TagFollow>> GetFollowsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<TagFollow>>("/v1/me/tag-follows", null, ct).ConfigureAwait(false)).Data;
}
