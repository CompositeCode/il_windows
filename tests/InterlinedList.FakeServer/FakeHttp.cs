using System.Text.Json;
using InterlinedList.Core.Json;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer;

/// <summary>An error the fake server answers with the API's envelope.</summary>
public sealed class FakeHttpException(int status, string code, string message, object? details = null, int? retryAfter = null) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public object? Details { get; } = details;
    public int? RetryAfter { get; } = retryAfter;
}

public static class FakeHttp
{
    public static FakeHttpException Error(int status, string code, string message, object? details = null) =>
        new(status, code, message, details);

    public static FakeHttpException NotFound(string what = "Not found.") => new(404, "not_found", what);

    public static FakeHttpException Validation(string field, string message) =>
        new(422, "validation_failed", "Check the highlighted fields.", new { fields = new Dictionary<string, string> { [field] = message } });

    public static IResult Json(object? value, int status = 200, string? etag = null) => new JsonResult(value, status, etag);

    public static IResult NoContent() => Results.StatusCode(204);

    /// <summary>A cursor page over an in-memory list; the cursor is the next offset.</summary>
    public static IResult Page<T>(HttpContext ctx, IEnumerable<T> items, int defaultLimit = 25)
    {
        var all = items.ToList();
        var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 100) : defaultLimit;
        var offset = 0;
        var cursor = ctx.Request.Query["cursor"].ToString();
        if (!string.IsNullOrEmpty(cursor) && !int.TryParse(cursor.Replace("c", ""), out offset))
            throw new FakeHttpException(400, "invalid_cursor", "That cursor isn't valid.");
        if (int.TryParse(ctx.Request.Query["offset"], out var o) && string.IsNullOrEmpty(cursor)) offset = o;
        var slice = all.Skip(offset).Take(limit).ToList();
        var hasMore = offset + limit < all.Count;
        long? total = ctx.Request.Query["include"].ToString().Contains("total") ? Math.Min(all.Count, 10_000) : null;
        return Json(new
        {
            data = slice,
            page = new { next_cursor = hasMore ? "c" + (offset + limit) : null, has_more = hasMore, total },
        });
    }

    public static IResult DataList<T>(IEnumerable<T> items) => Json(new { data = items.ToList() });

    public static async Task<JsonElement> BodyAsync(HttpContext ctx)
    {
        ctx.Request.EnableBuffering();
        ctx.Request.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
        return doc.RootElement.Clone();
    }

    public static async Task<T> BodyAsync<T>(HttpContext ctx)
    {
        var el = await BodyAsync(ctx);
        return el.Deserialize<T>(IlJson.Options)!;
    }

    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Has(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out _);

    public static bool? Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    public static long? Long(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

    public static List<string> StrList(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : new List<string>();

    /// <summary>Checks <c>If-Match</c> against the current version (<c>W/"12"</c>). Null header passes.</summary>
    public static void CheckIfMatch(HttpContext ctx, long currentVersion, bool required = false, object? conflictDetails = null)
    {
        var header = ctx.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrEmpty(header))
        {
            if (required) throw new FakeHttpException(428, "precondition_required", "Send If-Match.", new { current_version = currentVersion });
            return;
        }
        if (header == "*") return;
        var v = header.StartsWith("W/") ? header[2..] : header;
        if (!long.TryParse(v.Trim('"'), out var version))
            throw new FakeHttpException(400, "invalid_if_match", "If-Match isn't a valid version.");
        if (version != currentVersion)
            throw new FakeHttpException(409, "version_conflict", "This was changed since you loaded it.",
                conflictDetails ?? new { current_version = currentVersion });
    }

    public static string ETag(long version) => $"W/\"{version}\"";
}

/// <summary>Serializes with the client's JSON settings so shapes match the generated models.</summary>
internal sealed class JsonResult(object? value, int status, string? etag) : IResult
{
    public async Task ExecuteAsync(HttpContext ctx)
    {
        ctx.Response.StatusCode = status;
        if (etag is not null) ctx.Response.Headers.ETag = etag;
        ctx.Response.ContentType = "application/json";
        if (value is null) return;
        await JsonSerializer.SerializeAsync(ctx.Response.Body, value, value.GetType(), IlJson.Options);
    }
}
