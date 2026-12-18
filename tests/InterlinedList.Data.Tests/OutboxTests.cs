using System.Text.Json;
using Microsoft.Extensions.Time.Testing;

namespace InterlinedList.Data.Tests;

public sealed class OutboxTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly AccountCache _cache;

    public OutboxTests() => _cache = new AccountCache("u_ada", _dir.Path, _time);

    public void Dispose()
    {
        _cache.Dispose();
        _dir.Dispose();
    }

    private Outbox Outbox => _cache.Outbox;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Enqueue_keeps_method_path_body_keys_and_time()
    {
        var op = await Outbox.EnqueueAsync(new OutboxRequest("patch", "/v1/lists/l_1/rows/r_1",
            new { cells = new Dictionary<string, object> { ["f_title"] = "Dune" }, DisplayOrder = 2 },
            IdempotencyKey: "key-1", IfMatch: "W/\"7\"", Label: "Edit row"), Ct);

        var stored = await Outbox.GetAsync(op.Id, Ct);
        Assert.NotNull(stored);
        Assert.Equal("PATCH", stored.Method);
        Assert.Equal("/v1/lists/l_1/rows/r_1", stored.Path);
        Assert.Equal("{\"cells\":{\"f_title\":\"Dune\"},\"display_order\":2}", stored.Body);
        Assert.Equal("key-1", stored.IdempotencyKey);
        Assert.Equal("W/\"7\"", stored.IfMatch);
        Assert.Equal("Edit row", stored.Label);
        Assert.Equal(_time.GetUtcNow(), stored.CreatedAt);
        Assert.Equal(0, stored.Attempts);
        Assert.Equal(OutboxStatus.Pending, stored.Status);
        Assert.Equal(op, stored);
    }

    [Fact]
    public async Task Accepts_json_strings_and_elements_and_no_body()
    {
        var a = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/a", "{\"x\":1}"), Ct);
        var b = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/b", JsonDocument.Parse("{\"y\":2}").RootElement), Ct);
        var c = await Outbox.EnqueueAsync(new OutboxRequest("DELETE", "/v1/c"), Ct);
        Assert.Equal("{\"x\":1}", a.Body);
        Assert.Equal("{\"y\":2}", b.Body);
        Assert.Null(c.Body);
    }

    [Fact]
    public async Task Generates_an_idempotency_key_when_none_is_given()
    {
        var a = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages", new { content = "a" }), Ct);
        var b = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages", new { content = "a" }), Ct);
        Assert.True(Guid.TryParse(a.IdempotencyKey, out _));
        Assert.NotEqual(a.IdempotencyKey, b.IdempotencyKey);
    }

    [Theory]
    [InlineData("PUT", "/v1/documents/doc_1/content")]
    [InlineData("PATCH", "/v1/documents/doc_1/content/")]
    [InlineData("put", "/v1/documents/doc_1/content?force=true")]
    public async Task Refuses_document_content_writes(string method, string path)
    {
        Assert.True(Outbox.IsDocumentContentWrite(method, path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Outbox.EnqueueAsync(new OutboxRequest(method, path, "{}"), Ct));
        Assert.Equal(0, await Outbox.CountAsync(ct: Ct));
    }

    [Theory]
    [InlineData("PATCH", "/v1/documents/doc_1")]
    [InlineData("POST", "/v1/documents/doc_1/comments")]
    [InlineData("GET", "/v1/documents/doc_1/content")]
    public void Other_document_writes_are_not_content_writes(string method, string path)
    {
        Assert.False(Outbox.IsDocumentContentWrite(method, path));
    }

    [Fact]
    public async Task Refuses_reads()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Outbox.EnqueueAsync(new OutboxRequest("GET", "/v1/me"), Ct));
    }

    [Fact]
    public async Task Keeps_order_and_peeks_the_oldest()
    {
        var first = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/one"), Ct);
        await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/two"), Ct);
        await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/three"), Ct);

        Assert.Equal(["/v1/one", "/v1/two", "/v1/three"], (await Outbox.ListAsync(Ct)).Select(o => o.Path));
        Assert.Equal(first.Id, (await Outbox.PeekAsync(Ct))!.Id);

        await Outbox.MarkDoneAsync(first.Id, Ct);
        Assert.Equal("/v1/two", (await Outbox.PeekAsync(Ct))!.Path);
        Assert.Equal(2, await Outbox.CountAsync(ct: Ct));
    }

    [Fact]
    public async Task Failed_operations_stay_at_the_head_until_retried_or_discarded()
    {
        var first = await Outbox.EnqueueAsync(new OutboxRequest("PATCH", "/v1/rows/1", IfMatch: "W/\"1\""), Ct);
        await Outbox.EnqueueAsync(new OutboxRequest("PATCH", "/v1/rows/2"), Ct);

        await Outbox.MarkFailedAsync(first.Id, "Someone else changed this row.", Ct);
        var head = (await Outbox.PeekAsync(Ct))!;
        Assert.Equal(first.Id, head.Id);
        Assert.Equal(OutboxStatus.Failed, head.Status);
        Assert.Equal("Someone else changed this row.", head.LastError);
        Assert.Equal(1, head.Attempts);
        Assert.Equal(1, await Outbox.CountAsync(OutboxStatus.Failed, Ct));
        Assert.Equal(1, await Outbox.CountAsync(OutboxStatus.Pending, Ct));

        await Outbox.RetryAsync(first.Id, ifMatch: "W/\"2\"", Ct);
        head = (await Outbox.PeekAsync(Ct))!;
        Assert.Equal(OutboxStatus.Pending, head.Status);
        Assert.Equal("W/\"2\"", head.IfMatch);
        Assert.Null(head.LastError);

        await Outbox.DiscardAsync(first.Id, Ct);
        Assert.Equal("/v1/rows/2", (await Outbox.PeekAsync(Ct))!.Path);
    }

    [Fact]
    public async Task Records_transient_attempts()
    {
        var op = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages"), Ct);
        _time.Advance(TimeSpan.FromMinutes(5));
        await Outbox.RecordAttemptAsync(op.Id, "offline", Ct);
        await Outbox.RecordAttemptAsync(op.Id, "still offline", Ct);

        var stored = (await Outbox.GetAsync(op.Id, Ct))!;
        Assert.Equal(2, stored.Attempts);
        Assert.Equal("still offline", stored.LastError);
        Assert.Equal(OutboxStatus.Pending, stored.Status);
        Assert.Equal(_time.GetUtcNow(), stored.LastAttemptAt);
    }

    [Fact]
    public async Task Raises_changed()
    {
        var changes = 0;
        Outbox.Changed += (_, _) => changes++;
        var op = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/messages"), Ct);
        await Outbox.MarkDoneAsync(op.Id, Ct);
        await Outbox.MarkDoneAsync(op.Id, Ct); // nothing to remove: no event
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Survives_a_restart_with_failures_and_attempts()
    {
        var a = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/a", IdempotencyKey: "ka"), Ct);
        var b = await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/b", IdempotencyKey: "kb"), Ct);
        await Outbox.MarkFailedAsync(a.Id, "conflict", Ct);
        await Outbox.RecordAttemptAsync(b.Id, "offline", Ct);
        _cache.Dispose();

        using var reopened = new AccountCache("u_ada", _dir.Path, _time);
        var ops = await reopened.Outbox.ListAsync(Ct);
        Assert.Equal(["ka", "kb"], ops.Select(o => o.IdempotencyKey));
        Assert.Equal(OutboxStatus.Failed, ops[0].Status);
        Assert.Equal(1, ops[1].Attempts);

        var c = await reopened.Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/c"), Ct);
        Assert.True(c.Id > b.Id);
    }

    [Fact]
    public async Task Clear_removes_everything()
    {
        await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/a"), Ct);
        await Outbox.EnqueueAsync(new OutboxRequest("POST", "/v1/b"), Ct);
        await Outbox.ClearAsync(Ct);
        Assert.Null(await Outbox.PeekAsync(Ct));
    }
}
