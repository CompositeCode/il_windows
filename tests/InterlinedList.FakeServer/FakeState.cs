using System.Collections.Concurrent;

namespace InterlinedList.FakeServer;

/// <summary>Everything the fake server knows. Tests can read and change it directly.</summary>
public sealed class FakeState
{
    public object Gate { get; } = new();
    public List<FakeUser> Users { get; } = new();
    public List<FakeToken> Tokens { get; } = new();
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromDays(30);
    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();
    public Dictionary<string, (int Status, string Body)> IdempotencyCache { get; } = new();
    private readonly ConcurrentDictionary<Type, object> _stores = new();

    /// <summary>Per-feature state, created on first use.</summary>
    public T Store<T>() where T : new() => (T)_stores.GetOrAdd(typeof(T), _ => new T());

    /// <summary>Faults to inject: the next request matching method+path gets this error.</summary>
    public ConcurrentQueue<InjectedFault> Faults { get; } = new();

    public FakeUser AddUser(string email, string password, string handle, string displayName, string? mfaCode = null)
    {
        var user = new FakeUser
        {
            Id = FakeIds.New("u_"),
            Usr = "usr_" + FakeIds.New("")[..20].ToLowerInvariant(),
            Email = email,
            Password = password,
            Handle = handle,
            DisplayName = displayName,
            MfaCode = mfaCode,
        };
        lock (Gate) Users.Add(user);
        return user;
    }

    public FakeUser? UserByHandle(string handle)
    {
        lock (Gate) return Users.FirstOrDefault(u => string.Equals(u.Handle, handle.TrimStart('@'), StringComparison.OrdinalIgnoreCase));
    }

    public FakeUser? UserById(string idOrHandle)
    {
        lock (Gate) return Users.FirstOrDefault(u => u.Id == idOrHandle || u.Usr == idOrHandle) ?? UserByHandle(idOrHandle);
    }

    public FakeToken IssueToken(FakeUser user)
    {
        var token = new FakeToken
        {
            Access = "ilt_" + Guid.NewGuid().ToString("N"),
            Refresh = "ilr_" + Guid.NewGuid().ToString("N"),
            UserId = user.Id,
            ExpiresAt = DateTimeOffset.UtcNow + AccessTokenLifetime,
        };
        lock (Gate) Tokens.Add(token);
        return token;
    }

    /// <summary>Makes every access token for the user expired, so the next call must refresh.</summary>
    public void ExpireAccessTokens(FakeUser user)
    {
        lock (Gate)
            foreach (var t in Tokens.Where(t => t.UserId == user.Id)) t.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
    }

    // ── Hooks feature endpoints set ──

    public Func<FakeUser, long> ListCount { get; set; } = _ => 0;
    public Func<FakeUser, long> DocumentCount { get; set; } = _ => 0;
    public Func<FakeUser, long> ScheduledCount { get; set; } = _ => 0;
    /// <summary>Whether a user may receive a list/doc/dm channel (viewer or above).</summary>
    public Func<FakeUser, string, bool> CanSeeChannel { get; set; } = (_, _) => true;
    /// <summary>Runs when an import starts (kind, media id), e.g. to create a list from CSV.</summary>
    public Action<FakeUser, string, string>? ImportHandler { get; set; }

    public int TicketLifetimeSeconds { get; set; } = 60;

    /// <summary>Creates a job that finishes shortly after, publishing export.ready / import.done.</summary>
    public InterlinedList.Core.Models.Job AddJob(FakeUser user, string kind, List<string> kinds, string format, string scope, FakeServerHost host)
    {
        var job = new InterlinedList.Core.Models.Job
        {
            Id = FakeIds.New(kind == "export" ? "ex_" : "im_"),
            Status = "queued",
            Kind = kind,
            Kinds = kinds,
            Format = format,
            Scope = scope,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        lock (Gate) Store<Endpoints.JobStore>().Jobs.Add((user.Id, kind, job));
        _ = Task.Run(async () =>
        {
            await Task.Delay(150);
            job.Status = kind == "export" ? "ready" : "done";
            job.CompletedAt = DateTimeOffset.UtcNow.ToString("O");
            job.Bytes = 1234;
            host.Realtime.PublishToUser(user, kind == "export" ? "export.ready" : "import.done", new { id = job.Id, status = job.Status });
        });
        return job;
    }

    public IEnumerable<RecordedRequest> RequestsTo(string method, string pathPrefix) =>
        Requests.Where(r => r.Method == method && r.Path.StartsWith(pathPrefix, StringComparison.Ordinal));
}

public sealed record RecordedRequest(string Method, string Path, string Query, string? Body, IReadOnlyDictionary<string, string> Headers, string? UserId);

public sealed record InjectedFault(string Method, string Path, int Status, string Code, string Message, int? RetryAfterSeconds = null);
