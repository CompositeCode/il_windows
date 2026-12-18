using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace InterlinedList.Realtime.Tests;

/// <summary>An in-memory WebSocket: the test pushes server messages and reads what the client sent.</summary>
public sealed class FakeTransport : IWebSocketTransport
{
    private readonly Channel<string?> _incoming = Channel.CreateUnbounded<string?>();

    public FakeTransport(DateTimeOffset createdAt) => CreatedAt = createdAt;

    public DateTimeOffset CreatedAt { get; }
    public Uri? Endpoint { get; private set; }
    public IReadOnlyList<string> Subprotocols { get; private set; } = [];
    public ConcurrentQueue<string> Sent { get; } = new();
    public bool Disposed { get; private set; }
    public Exception? FailConnect { get; set; }

    public IEnumerable<JsonElement> SentJson => Sent.Select(s => JsonDocument.Parse(s).RootElement.Clone());

    public IEnumerable<JsonElement> SentOfType(string type) =>
        SentJson.Where(e => e.TryGetProperty("type", out var t) && t.GetString() == type);

    public Task ConnectAsync(Uri endpoint, IReadOnlyList<string> subprotocols, CancellationToken ct)
    {
        Endpoint = endpoint;
        Subprotocols = subprotocols;
        return FailConnect is { } e ? Task.FromException(e) : Task.CompletedTask;
    }

    public Task SendAsync(string text, CancellationToken ct)
    {
        if (Disposed) throw new ObjectDisposedException(nameof(FakeTransport));
        Sent.Enqueue(text);
        return Task.CompletedTask;
    }

    public async Task<string?> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

    /// <summary>A message from the server.</summary>
    public void Push(string json) => _incoming.Writer.TryWrite(json);

    public void Ack(int? connectionTimeoutMs = null) => Push(connectionTimeoutMs is { } ms
        ? $$"""{"type":"connection_ack","connectionTimeoutMs":{{ms}}}"""
        : """{"type":"connection_ack"}""");

    /// <summary>A <c>data</c> message for a subscription id, with the event as a JSON string (as AppSync sends it).</summary>
    public void Data(string subscriptionId, object evt) =>
        Push(JsonSerializer.Serialize(new { type = "data", id = subscriptionId, @event = JsonSerializer.Serialize(evt) }));

    /// <summary>The server closed the socket.</summary>
    public void Close() => _incoming.Writer.TryWrite(null);

    /// <summary>The subscription id the client used for a wire channel.</summary>
    public string SubscriptionId(string wireChannel) =>
        SentOfType("subscribe").Single(s => s.GetProperty("channel").GetString() == wireChannel).GetProperty("id").GetString()!;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
