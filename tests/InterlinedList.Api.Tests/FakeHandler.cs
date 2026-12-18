using System.Collections.Concurrent;
using System.Net;
using System.Text;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;

namespace InterlinedList.Api.Tests;

/// <summary>A request as the server saw it (headers and body captured before disposal).</summary>
public sealed record SeenRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string? Body)
{
    public string Path => Uri.AbsolutePath;
    public string? Header(string name) => Headers.GetValueOrDefault(name);
    public string? Bearer => Header("Authorization") is { } a && a.StartsWith("Bearer ", StringComparison.Ordinal) ? a[7..] : null;
}

/// <summary>An <see cref="HttpMessageHandler"/> answered by a script.</summary>
public sealed class FakeHandler(Func<SeenRequest, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public ConcurrentQueue<SeenRequest> Requests { get; } = new();

    public IEnumerable<SeenRequest> To(string path) => Requests.Where(r => r.Path == path);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
        string? body = null;
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
            body = await request.Content.ReadAsStringAsync(ct);
        }
        var seen = new SeenRequest(request.Method, request.RequestUri!, headers, body);
        Requests.Enqueue(seen);
        var response = await respond(seen, ct);
        response.RequestMessage ??= request;
        return response;
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        configure?.Invoke(response);
        return response;
    }

    public static HttpResponseMessage Error(HttpStatusCode status, string code, string message = "Nope.", string details = "{}") =>
        Json(status, $$$"""{"error":{"code":"{{{code}}}","message":"{{{message}}}","details":{{{details}}}}}""");
}

/// <summary>An <see cref="ApiClient"/> over a <see cref="FakeHandler"/> with an in-memory session store.</summary>
public sealed class Harness
{
    public static readonly Uri Base = new("https://api.test");

    public Harness(Func<SeenRequest, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        Handler = new FakeHandler(respond);
        Store = new InMemorySecureStore();
        Sessions = new SessionStore(Store);
        Options = new ApiOptions { BaseUrl = Base, UserAgent = "InterlinedList-Windows-Tests/1.0", DeviceLabel = "Test PC" };
        Api = new ApiClient(new HttpClient(Handler), Sessions, Options);
        Api.SessionEnded += (_, e) => { lock (Ended) Ended.Add(e); };
    }

    public Harness(Func<SeenRequest, HttpResponseMessage> respond) : this((r, _) => Task.FromResult(respond(r))) { }

    public FakeHandler Handler { get; }
    public InMemorySecureStore Store { get; }
    public SessionStore Sessions { get; }
    public ApiOptions Options { get; }
    public ApiClient Api { get; }
    public List<SessionEndedEventArgs> Ended { get; } = new();

    public AccountSession SignIn(string id = "u_ada", string access = "ilt_old", string refresh = "ilr_old")
    {
        var session = new AccountSession(id, id[2..], "Name " + id, access, refresh,
            DateTimeOffset.UtcNow.AddDays(30), DateTimeOffset.UtcNow);
        Sessions.Save(session);
        return session;
    }
}
