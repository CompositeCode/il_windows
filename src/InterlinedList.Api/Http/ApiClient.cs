using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using InterlinedList.Api.Auth;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InterlinedList.Api.Http;

/// <summary>
/// The HTTP pipeline every feature client uses: bearer tokens for the active account, one
/// serialised refresh per device, the error envelope, ETags and idempotency keys
/// (Conventions guide).
/// </summary>
public sealed class ApiClient
{
    private readonly HttpClient _http;
    private readonly SessionStore _sessions;
    private readonly ApiOptions _options;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public ApiClient(HttpClient http, SessionStore sessions, ApiOptions options, ILogger<ApiClient>? log = null)
    {
        _http = http;
        _sessions = sessions;
        _options = options;
        _log = (ILogger?)log ?? NullLogger.Instance;
        if (_http.BaseAddress is null) _http.BaseAddress = options.BaseUrl;
        if (_http.Timeout == TimeSpan.FromSeconds(100)) _http.Timeout = options.Timeout;
    }

    public ApiOptions Options => _options;

    public SessionStore Sessions => _sessions;

    /// <summary>Raised when an account's session can't continue (refresh failed or access ended).</summary>
    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <summary>Optional override of the account to act as; defaults to the active account.</summary>
    public string? AccountIdOverride { get; set; }

    // ── Convenience verbs ──

    public async Task<T> GetAsync<T>(string path, RequestOptions? options = null, CancellationToken ct = default) =>
        (await SendAsync<T>(HttpMethod.Get, path, null, options, ct).ConfigureAwait(false)).Value;

    public async Task<T> PostAsync<T>(string path, object? body = null, RequestOptions? options = null, CancellationToken ct = default) =>
        (await SendAsync<T>(HttpMethod.Post, path, body, options, ct).ConfigureAwait(false)).Value;

    public async Task<T> PutAsync<T>(string path, object? body = null, RequestOptions? options = null, CancellationToken ct = default) =>
        (await SendAsync<T>(HttpMethod.Put, path, body, options, ct).ConfigureAwait(false)).Value;

    public async Task<T> PatchAsync<T>(string path, object? body = null, RequestOptions? options = null, CancellationToken ct = default) =>
        (await SendAsync<T>(HttpMethod.Patch, path, body, options, ct).ConfigureAwait(false)).Value;

    public Task<ApiResponse<JsonElement>> DeleteAsync(string path, RequestOptions? options = null, CancellationToken ct = default) =>
        SendAsync<JsonElement>(HttpMethod.Delete, path, null, options, ct);

    /// <summary>Walks every page of a cursor-paged collection.</summary>
    public async IAsyncEnumerable<T> PageAllAsync<T>(string path, RequestOptions? options = null, int limit = 100,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? cursor = null;
        do
        {
            var page = await GetPageAsync<T>(path, new PageRequest(limit, cursor), options, ct).ConfigureAwait(false);
            foreach (var item in page.Data) yield return item;
            cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        } while (cursor is not null);
    }

    public Task<Page<T>> GetPageAsync<T>(string path, PageRequest? page = null, RequestOptions? options = null, CancellationToken ct = default)
    {
        var query = new Dictionary<string, string?>(options?.Query ?? new Dictionary<string, string?>());
        if (page?.Limit is { } l) query["limit"] = l.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (page?.Cursor is { } c) query["cursor"] = c;
        return GetAsync<Page<T>>(path, (options ?? new RequestOptions()) with { Query = query }, ct);
    }

    // ── Binary ──

    public async Task<ApiResponse<byte[]>> GetBytesAsync(string path, RequestOptions? options = null, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(HttpMethod.Get, path, () => null, options, ct).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return new ApiResponse<byte[]>(bytes, (int)response.StatusCode, ETagOf(response), HeadersOf(response));
    }

    public Task<ApiResponse<T>> PostBytesAsync<T>(string path, byte[] bytes, string contentType, RequestOptions? options = null, CancellationToken ct = default) =>
        SendCoreAsync<T>(HttpMethod.Post, path, () =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            return content;
        }, options, ct);

    // ── Core ──

    public Task<ApiResponse<T>> SendAsync<T>(HttpMethod method, string path, object? body, RequestOptions? options = null, CancellationToken ct = default) =>
        SendCoreAsync<T>(method, path, () => body is null ? null : JsonContent(body), options, ct);

    private async Task<ApiResponse<T>> SendCoreAsync<T>(HttpMethod method, string path, Func<HttpContent?> content,
        RequestOptions? options, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, content, options, ct).ConfigureAwait(false);
        var value = await ReadAsync<T>(response, ct).ConfigureAwait(false);
        return new ApiResponse<T>(value, (int)response.StatusCode, ETagOf(response), HeadersOf(response));
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, Func<HttpContent?> content,
        RequestOptions? options, CancellationToken ct)
    {
        options ??= new RequestOptions();
        var session = options.Anonymous ? null : CurrentSession();
        var response = await SendOnceAsync(method, path, content(), options, session?.AccessToken, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized && session is not null)
        {
            var error = await PeekErrorAsync(response, ct).ConfigureAwait(false);
            if (error.Code == ErrorCodes.Unauthenticated)
            {
                response.Dispose();
                var refreshed = await RefreshAsync(session, ct).ConfigureAwait(false);
                response = await SendOnceAsync(method, path, content(), options, refreshed.AccessToken, ct).ConfigureAwait(false);
            }
            else if (error.Code == ErrorCodes.SubscriptionRequired)
            {
                SessionEnded?.Invoke(this, new SessionEndedEventArgs(session.AccountId, SessionEndReason.AccessEnded, error.Message));
            }
        }

        if (!response.IsSuccessStatusCode)
        {
            var ex = await ToExceptionAsync(response, ct).ConfigureAwait(false);
            response.Dispose();
            throw ex;
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, HttpContent? content,
        RequestOptions options, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, BuildUri(path, options.Query)) { Content = content };
        request.Headers.UserAgent.ParseAdd(_options.UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (options.IfMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", options.IfMatch);
        if (options.IdempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", options.IdempotencyKey);
        if (options.Headers is not null)
            foreach (var (k, v) in options.Headers) request.Headers.TryAddWithoutValidation(k, v);
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new ApiException(0, ErrorCodes.Network, "Can't reach InterlinedList. Check your connection.", null, null, null);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(HttpStatusCode.RequestTimeout, ErrorCodes.Network, "InterlinedList took too long to answer.");
        }
    }

    private AccountSession? CurrentSession() =>
        AccountIdOverride is { } id ? _sessions.Get(id) : _sessions.Active;

    /// <summary>
    /// Refreshes the account's token pair. Only one refresh runs at a time per device; a caller that
    /// waited finds the newer pair another caller stored and uses it (Building a native app guide).
    /// </summary>
    public async Task<AccountSession> RefreshAsync(AccountSession used, CancellationToken ct = default)
    {
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = _sessions.Get(used.AccountId);
            if (current is null)
                throw EndSession(used.AccountId, SessionEndReason.SignInRequired, "Signed out.");
            if (current.AccessToken != used.AccessToken) return current; // someone else refreshed

            using var response = await SendOnceAsync(HttpMethod.Post, "/v1/auth/refresh",
                JsonContent(new { refresh_token = current.RefreshToken }), new RequestOptions { Anonymous = true }, null, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var tokens = await ReadAsync<DeviceTokens>(response, ct).ConfigureAwait(false);
                var expires = DateTimeOffset.TryParse(tokens.ExpiresAt, out var e) ? e : DateTimeOffset.UtcNow.AddDays(30);
                _sessions.UpdateTokens(current.AccountId, tokens.Token, tokens.RefreshToken, expires);
                _log.LogInformation("Refreshed device token for {Account}", current.AccountId);
                return _sessions.Get(current.AccountId)!;
            }

            var error = await PeekErrorAsync(response, ct).ConfigureAwait(false);
            // Lost a race with another process: a newer pair may already be stored.
            var latest = _sessions.Get(used.AccountId);
            if (latest is not null && latest.RefreshToken != current.RefreshToken) return latest;

            throw EndSession(current.AccountId,
                error.Code == ErrorCodes.SubscriptionRequired ? SessionEndReason.AccessEnded : SessionEndReason.SignInRequired,
                error.Message);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private ApiException EndSession(string accountId, SessionEndReason reason, string message)
    {
        SessionEnded?.Invoke(this, new SessionEndedEventArgs(accountId, reason, message));
        return new ApiException(HttpStatusCode.Unauthorized,
            reason == SessionEndReason.AccessEnded ? ErrorCodes.SubscriptionRequired : ErrorCodes.Unauthenticated,
            reason == SessionEndReason.AccessEnded ? "Your access to InterlinedList has ended." : "Please sign in again.");
    }

    // ── Helpers ──

    private Uri BuildUri(string path, IReadOnlyDictionary<string, string?>? query)
    {
        var sb = new StringBuilder(path);
        if (query is { Count: > 0 })
        {
            var first = !path.Contains('?');
            foreach (var (k, v) in query)
            {
                if (v is null) continue;
                sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
                first = false;
            }
        }
        return new Uri(sb.ToString(), UriKind.Relative);
    }

    private static HttpContent JsonContent(object body)
    {
        var json = body is JsonElement el ? el.GetRawText() : JsonSerializer.Serialize(body, body.GetType(), IlJson.Options);
        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (typeof(T) == typeof(byte[]))
            return (T)(object)await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            if (typeof(T) == typeof(JsonElement)) return (T)(object)default(JsonElement);
            return default!;
        }
        if (typeof(T) == typeof(string)) return (T)(object)text;
        return JsonSerializer.Deserialize<T>(text, IlJson.Options)!;
    }

    private static async Task<(string Code, string Message)> PeekErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await response.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var e = doc.RootElement.GetProperty("error");
            return (e.GetProperty("code").GetString() ?? "", e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "");
        }
        catch (Exception)
        {
            return ("", text);
        }
    }

    private static async Task<ApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string code = response.StatusCode switch
        {
            HttpStatusCode.NotFound => ErrorCodes.NotFound,
            HttpStatusCode.Forbidden => ErrorCodes.Forbidden,
            HttpStatusCode.TooManyRequests => ErrorCodes.RateLimited,
            _ => "http_" + (int)response.StatusCode,
        };
        var message = $"Something went wrong ({(int)response.StatusCode}).";
        JsonElement? details = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var e))
            {
                code = e.TryGetProperty("code", out var c) ? c.GetString() ?? code : code;
                message = e.TryGetProperty("message", out var m) ? m.GetString() ?? message : message;
                if (e.TryGetProperty("details", out var d)) details = d.Clone();
            }
        }
        catch (JsonException)
        {
        }

        TimeSpan? retryAfter = null;
        if (response.Headers.RetryAfter is { } ra)
            retryAfter = ra.Delta ?? (ra.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        else if (details is { ValueKind: JsonValueKind.Object } dd && dd.TryGetProperty("retry_after", out var r) && r.TryGetDouble(out var secs))
            retryAfter = TimeSpan.FromSeconds(secs);

        var requestId = response.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
        return new ApiException(response.StatusCode, code, message, details, retryAfter, requestId);
    }

    private static string? ETagOf(HttpResponseMessage response) =>
        response.Headers.ETag?.ToString() ??
        (response.Headers.TryGetValues("ETag", out var v) ? v.FirstOrDefault() : null);

    private static IReadOnlyDictionary<string, string> HeadersOf(HttpResponseMessage response)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in response.Headers) d[h.Key] = string.Join(",", h.Value);
        foreach (var h in response.Content.Headers) d[h.Key] = string.Join(",", h.Value);
        return d;
    }
}
