using System.Net;
using System.Text.Json;

namespace InterlinedList.Core.Errors;

/// <summary>An error response in the API's envelope: <c>{error: {code, message, details}}</c>.</summary>
public sealed class ApiException : Exception
{
    public ApiException(HttpStatusCode status, string code, string message, JsonElement? details = null,
        TimeSpan? retryAfter = null, string? requestId = null)
        : base(message)
    {
        Status = status;
        Code = code;
        Details = details;
        RetryAfter = retryAfter;
        RequestId = requestId;
    }

    public HttpStatusCode Status { get; }

    /// <summary>snake_case error code, see <see cref="ErrorCodes"/>.</summary>
    public string Code { get; }

    public JsonElement? Details { get; }

    public TimeSpan? RetryAfter { get; }

    public string? RequestId { get; }

    public bool Is(string code) => string.Equals(Code, code, StringComparison.Ordinal);

    /// <summary>Validation messages by field from <c>details.fields</c>, if present.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors
    {
        get
        {
            var result = new Dictionary<string, string>();
            if (Details is { ValueKind: JsonValueKind.Object } d &&
                d.TryGetProperty("fields", out var fields))
            {
                if (fields.ValueKind == JsonValueKind.Object)
                {
                    foreach (var f in fields.EnumerateObject())
                        result[f.Name] = f.Value.ValueKind == JsonValueKind.String ? f.Value.GetString()! : f.Value.ToString();
                }
                else if (fields.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in fields.EnumerateArray())
                    {
                        var name = f.TryGetProperty("field", out var n) ? n.GetString() : null;
                        var msg = f.TryGetProperty("message", out var m) ? m.GetString()
                            : f.TryGetProperty("code", out var c) ? c.GetString() : f.ToString();
                        if (name is not null) result[name] = msg ?? "";
                    }
                }
            }
            return result;
        }
    }
}
