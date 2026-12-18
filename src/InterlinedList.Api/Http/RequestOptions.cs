namespace InterlinedList.Api.Http;

/// <summary>Per-request headers and query values.</summary>
public sealed record RequestOptions
{
    public string? IfMatch { get; init; }
    public string? IdempotencyKey { get; init; }
    public IReadOnlyDictionary<string, string?>? Query { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    /// <summary>Send without the account's bearer token (public endpoints, sign-in).</summary>
    public bool Anonymous { get; init; }

    public static RequestOptions WithQuery(params (string Key, object? Value)[] values) => new()
    {
        Query = values.Where(v => v.Value is not null)
            .ToDictionary(v => v.Key, v => (string?)(v.Value is bool b ? (b ? "true" : "false") : Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture))),
    };
}

/// <summary>A response with the headers the client needs.</summary>
public sealed record ApiResponse<T>(T Value, int Status, string? ETag, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The version inside a weak ETag (<c>W/"12"</c> → <c>12</c>).</summary>
    public string? Version => ETagValue.Version(ETag);
}

public static class ETagValue
{
    public static string? Version(string? etag)
    {
        if (string.IsNullOrEmpty(etag)) return null;
        var v = etag.StartsWith("W/", StringComparison.Ordinal) ? etag[2..] : etag;
        return v.Trim('"');
    }

    public static string Weak(string version) => $"W/\"{version}\"";
}
