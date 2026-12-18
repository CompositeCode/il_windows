using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// <c>GET /v1/search</c> results. The contract's <c>SearchResults</c> is a union keyed by <c>type</c>
/// (generated as nothing), so the items are kept raw and read with the typed accessors.
/// </summary>
public sealed class SearchResults
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "messages";

    [JsonPropertyName("data")]
    public List<JsonElement> Data { get; set; } = new();

    [JsonPropertyName("page")]
    public PageInfo PageInfo { get; set; } = new();

    public List<Message> Messages() => As<Message>();
    public List<Profile> People() => As<Profile>();
    public List<SearchTag> Tags() => As<SearchTag>();
    public List<List> Lists() => As<List>();
    public List<DocumentMeta> Documents() => As<DocumentMeta>();

    private List<T> As<T>() => Data.Select(e => e.Deserialize<T>(IlJson.Options)!).Where(x => x is not null).ToList();
}

/// <summary>A tag match in search results.</summary>
public sealed class SearchTag
{
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = "";

    [JsonPropertyName("uses")]
    public long Uses { get; set; }
}

/// <summary>Search across messages, people, tags, lists and documents, and trending tags (spec §13).</summary>
public sealed class SearchClient(ApiClient api)
{
    public static readonly IReadOnlyList<string> Types = ["messages", "people", "tags", "lists", "documents"];

    /// <summary>Only <c>type=messages</c> pages; other types return the best <c>limit</c> matches.</summary>
    public Task<SearchResults> SearchAsync(string q, string type = "messages", string? tag = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetAsync<SearchResults>("/v1/search", RequestOptions.WithQuery(
            ("q", q), ("type", type), ("tag", type is "lists" or "documents" ? tag : null),
            ("limit", page?.Limit), ("cursor", type == "messages" ? page?.Cursor : null)), ct);

    /// <summary>Trending tags (the Explore rail); <paramref name="window"/> is <c>day</c>, <c>week</c> or <c>month</c>.</summary>
    public Task<TrendingTags> GetTrendingTagsAsync(string window = "day", int limit = 10, CancellationToken ct = default) =>
        api.GetAsync<TrendingTags>("/v1/tags/trending", RequestOptions.WithQuery(("window", window), ("limit", limit)), ct);
}
