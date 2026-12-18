using System.Net;
using InterlinedList.Core.Errors;
using Microsoft.Data.Sqlite;

namespace InterlinedList.Data.Tests;

public sealed class OutboxReplayerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly AccountCache _cache;
    private readonly List<OutboxOperation> _sent = new();
    private readonly Queue<Exception?> _script = new();

    public OutboxReplayerTests() => _cache = new AccountCache("u_ada", _dir.Path);

    public void Dispose()
    {
        _cache.Dispose();
        _dir.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A send delegate that records each call and throws the next scripted error, if any.</summary>
    private Task Send(OutboxOperation op, CancellationToken ct)
    {
        lock (_sent) _sent.Add(op);
        if (_script.TryDequeue(out var e) && e is not null) throw e;
        return Task.CompletedTask;
    }

    private OutboxReplayer Replayer(int maxServerAttempts = 8) =>
        new(_cache.Outbox, Send) { MaxServerAttempts = maxServerAttempts };

    private Task<OutboxOperation> Enqueue(string path, string method = "POST") =>
        _cache.Outbox.EnqueueAsync(new OutboxRequest(method, path, new { n = path }, IdempotencyKey: "key" + path), Ct);

    private static ApiException Error(HttpStatusCode status, string code) => new(status, code, code);

    [Fact]
    public async Task Replays_everything_in_order_with_the_stored_keys()
    {
        await Enqueue("/v1/1");
        await Enqueue("/v1/2", "PATCH");
        await Enqueue("/v1/3", "DELETE");
        var sentEvents = 0;
        var replayer = Replayer();
        replayer.Sent += (_, _) => sentEvents++;

        var result = await replayer.ReplayAsync(Ct);

        Assert.Equal(OutboxReplayStop.Empty, result.Stop);
        Assert.Equal(3, result.Sent);
        Assert.Equal(3, sentEvents);
        Assert.Equal(["/v1/1", "/v1/2", "/v1/3"], _sent.Select(o => o.Path));
        Assert.Equal(["POST", "PATCH", "DELETE"], _sent.Select(o => o.Method));
        Assert.Equal(["key/v1/1", "key/v1/2", "key/v1/3"], _sent.Select(o => o.IdempotencyKey));
        Assert.Equal(0, await _cache.Outbox.CountAsync(ct: Ct));
    }

    [Fact]
    public async Task An_empty_outbox_sends_nothing()
    {
        var result = await Replayer().ReplayAsync(Ct);
        Assert.Equal(new OutboxReplayResult(0, OutboxReplayStop.Empty, null, null), result);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task Stops_when_offline_and_resumes_in_order_later()
    {
        await Enqueue("/v1/1");
        await Enqueue("/v1/2");
        await Enqueue("/v1/3");
        _script.Enqueue(null);
        _script.Enqueue(Error(0, ErrorCodes.Network));

        var first = await Replayer().ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.Transient, first.Stop);
        Assert.Equal(1, first.Sent);
        Assert.Equal("/v1/2", first.StoppedAt!.Path);
        Assert.Equal(["/v1/1", "/v1/2"], _sent.Select(o => o.Path));
        var head = (await _cache.Outbox.PeekAsync(Ct))!;
        Assert.Equal("/v1/2", head.Path);
        Assert.Equal(1, head.Attempts);
        Assert.Equal(OutboxStatus.Pending, head.Status);

        _sent.Clear();
        var second = await Replayer().ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.Empty, second.Stop);
        Assert.Equal(["/v1/2", "/v1/3"], _sent.Select(o => o.Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "http_503")]
    [InlineData(HttpStatusCode.TooManyRequests, ErrorCodes.RateLimited)]
    [InlineData(HttpStatusCode.Conflict, ErrorCodes.IdempotencyInProgress)]
    [InlineData(HttpStatusCode.RequestTimeout, ErrorCodes.Network)]
    public async Task Transient_server_errors_keep_the_operation_pending(HttpStatusCode status, string code)
    {
        await Enqueue("/v1/1");
        await Enqueue("/v1/2");
        _script.Enqueue(Error(status, code));

        var result = await Replayer().ReplayAsync(Ct);

        Assert.Equal(OutboxReplayStop.Transient, result.Stop);
        Assert.Single(_sent);
        Assert.Equal(OutboxStatus.Pending, (await _cache.Outbox.PeekAsync(Ct))!.Status);
    }

    [Fact]
    public async Task Plain_network_exceptions_are_transient()
    {
        await Enqueue("/v1/1");
        _script.Enqueue(new HttpRequestException("no route"));
        var result = await Replayer().ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.Transient, result.Stop);
        Assert.Equal(1, (await _cache.Outbox.PeekAsync(Ct))!.Attempts);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, ErrorCodes.VersionConflict)]
    [InlineData(HttpStatusCode.PreconditionFailed, ErrorCodes.VersionConflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ErrorCodes.ValidationFailed)]
    [InlineData(HttpStatusCode.NotFound, ErrorCodes.NotFound)]
    [InlineData(HttpStatusCode.Forbidden, ErrorCodes.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ErrorCodes.IdempotencyKeyReused)]
    public async Task A_refused_operation_fails_and_blocks_the_rest(HttpStatusCode status, string code)
    {
        await Enqueue("/v1/1");
        await Enqueue("/v1/2");
        await Enqueue("/v1/3");
        _script.Enqueue(null);
        _script.Enqueue(Error(status, code));
        OutboxFailedEventArgs? failed = null;
        var replayer = Replayer();
        replayer.Failed += (_, e) => failed = e;

        var result = await replayer.ReplayAsync(Ct);

        Assert.Equal(OutboxReplayStop.Blocked, result.Stop);
        Assert.Equal(1, result.Sent);
        Assert.Equal("/v1/2", failed!.Operation.Path);
        Assert.Equal(code, failed.Error);
        Assert.Equal(["/v1/1", "/v1/2"], _sent.Select(o => o.Path));

        // Later passes don't skip past the failure.
        _sent.Clear();
        var again = await replayer.ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.Blocked, again.Stop);
        Assert.Empty(_sent);

        // Once the person resolves it, the queue continues in order.
        await _cache.Outbox.RetryAsync(result.StoppedAt!.Id, ct: Ct);
        var resumed = await replayer.ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.Empty, resumed.Stop);
        Assert.Equal(["/v1/2", "/v1/3"], _sent.Select(o => o.Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ErrorCodes.Unauthenticated)]
    [InlineData(HttpStatusCode.Unauthorized, ErrorCodes.SubscriptionRequired)]
    public async Task Stops_without_failing_when_the_session_ends(HttpStatusCode status, string code)
    {
        await Enqueue("/v1/1");
        _script.Enqueue(Error(status, code));

        var result = await Replayer().ReplayAsync(Ct);

        Assert.Equal(OutboxReplayStop.SessionEnded, result.Stop);
        var head = (await _cache.Outbox.PeekAsync(Ct))!;
        Assert.Equal(OutboxStatus.Pending, head.Status);
        Assert.Equal(0, head.Attempts);
    }

    [Fact]
    public async Task Repeated_server_errors_eventually_fail_the_operation()
    {
        await Enqueue("/v1/1");
        var replayer = Replayer(maxServerAttempts: 3);
        for (var i = 0; i < 2; i++)
        {
            _script.Enqueue(Error(HttpStatusCode.InternalServerError, "http_500"));
            Assert.Equal(OutboxReplayStop.Transient, (await replayer.ReplayAsync(Ct)).Stop);
        }
        _script.Enqueue(Error(HttpStatusCode.InternalServerError, "http_500"));
        Assert.Equal(OutboxReplayStop.Blocked, (await replayer.ReplayAsync(Ct)).Stop);
        Assert.Equal(OutboxStatus.Failed, (await _cache.Outbox.PeekAsync(Ct))!.Status);
    }

    [Fact]
    public async Task Network_errors_never_fail_the_operation()
    {
        await Enqueue("/v1/1");
        var replayer = Replayer(maxServerAttempts: 2);
        for (var i = 0; i < 5; i++)
        {
            _script.Enqueue(Error(0, ErrorCodes.Network));
            Assert.Equal(OutboxReplayStop.Transient, (await replayer.ReplayAsync(Ct)).Stop);
        }
        var head = (await _cache.Outbox.PeekAsync(Ct))!;
        Assert.Equal(OutboxStatus.Pending, head.Status);
        Assert.Equal(5, head.Attempts);
    }

    [Fact]
    public async Task Never_replays_document_content_even_if_one_was_stored()
    {
        // Simulate a row written by some other path (an older build, a bug): the replayer still refuses it.
        using (var connection = new SqliteConnection($"Data Source={_cache.DatabasePath}"))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO outbox (method, path, body, idempotency_key, created_at) VALUES ('PUT', '/v1/documents/doc_1/content', '{}', 'k', 0);";
            insert.ExecuteNonQuery();
        }
        await Enqueue("/v1/after");
        OutboxFailedEventArgs? failed = null;
        var replayer = Replayer();
        replayer.Failed += (_, e) => failed = e;

        var result = await replayer.ReplayAsync(Ct);

        Assert.Equal(OutboxReplayStop.Blocked, result.Stop);
        Assert.Empty(_sent);
        Assert.Equal("/v1/documents/doc_1/content", failed!.Operation.Path);
        Assert.Equal(OutboxStatus.Failed, (await _cache.Outbox.PeekAsync(Ct))!.Status);
    }

    [Fact]
    public async Task Replays_after_a_restart()
    {
        await Enqueue("/v1/1");
        await Enqueue("/v1/2");
        _cache.Dispose();

        using var reopened = new AccountCache("u_ada", _dir.Path);
        var result = await new OutboxReplayer(reopened.Outbox, Send).ReplayAsync(Ct);

        Assert.Equal(2, result.Sent);
        Assert.Equal(["/v1/1", "/v1/2"], _sent.Select(o => o.Path));
    }

    [Fact]
    public async Task Only_one_pass_runs_at_a_time()
    {
        await Enqueue("/v1/1");
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var replayer = new OutboxReplayer(_cache.Outbox, async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
        });

        var first = replayer.ReplayAsync(Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(replayer.IsRunning);
        var second = await replayer.ReplayAsync(Ct);
        Assert.Equal(OutboxReplayStop.AlreadyRunning, second.Stop);

        release.SetResult();
        Assert.Equal(1, (await first).Sent);
        Assert.False(replayer.IsRunning);
    }

    [Fact]
    public async Task Cancellation_stops_the_pass_and_keeps_the_operation()
    {
        await Enqueue("/v1/1");
        using var cts = new CancellationTokenSource();
        var replayer = new OutboxReplayer(_cache.Outbox, (_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replayer.ReplayAsync(cts.Token));
        Assert.Equal(1, await _cache.Outbox.CountAsync(ct: Ct));
    }
}
