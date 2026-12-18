using System.Text.Json;
using System.Text.Json.Serialization;

namespace InterlinedList.Core.Models;

/// <summary>A cursor-paged collection: <c>{data, page: {next_cursor, has_more, total?}}</c>.</summary>
public sealed class Page<T>
{
    [JsonPropertyName("data")]
    public List<T> Data { get; set; } = new();

    [JsonPropertyName("page")]
    public PageInfo PageInfo { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class PageInfo
{
    [JsonPropertyName("next_cursor")]
    public string? NextCursor { get; set; }

    [JsonPropertyName("has_more")]
    public bool HasMore { get; set; }

    [JsonPropertyName("total")]
    public long? Total { get; set; }
}

/// <summary>A small, capped collection with no paging: <c>{data}</c>.</summary>
public sealed class DataList<T>
{
    [JsonPropertyName("data")]
    public List<T> Data { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary>Query options for a cursor-paged request.</summary>
public sealed record PageRequest(int? Limit = null, string? Cursor = null)
{
    public static PageRequest First(int limit = 25) => new(limit);
}
