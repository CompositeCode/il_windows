using System.Collections.Concurrent;
using InterlinedList.Core.Models;
using Microsoft.Extensions.Time.Testing;

namespace InterlinedList.Realtime.Tests;

/// <summary>A <see cref="RealtimeClient"/> wired to fake transports, a scripted ticket source and a fake clock.</summary>
public sealed class RealtimeHarness : IAsyncDisposable
{
    public const string Usr = "usr_1";
    public const string WsEndpoint = "wss://rt.example.test/event/realtime";
    public const string HttpEndpoint = "https://api.example.test/event";

    private int _tickets;

    public RealtimeHarness()
    {
        Client = new RealtimeClient(TicketAsync, CreateTransport, Time);
        Client.EventReceived += (_, e) => { lock (Events) Events.Add(e); };
        Client.Connected += (_, _) => Interlocked.Increment(ref _connected);
        Client.SessionEnded += (_, e) => { lock (Ended) Ended.Add(e); };
        Client.StateChanged += (_, s) => States.Enqueue(s);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero));
    public RealtimeClient Client { get; }
    public List<FakeTransport> Transports { get; } = new();
    public ConcurrentQueue<(List<string> Requested, DateTimeOffset At)> TicketRequests { get; } = new();
    public List<RealtimeEvent> Events { get; } = new();
    public List<SessionRevokedEventArgs> Ended { get; } = new();
    public ConcurrentQueue<RealtimeState> States { get; } = new();
    public int ConnectedCount => Volatile.Read(ref _connected);
    private int _connected;

    /// <summary>Errors the next ticket requests throw, in order.</summary>
    public ConcurrentQueue<Exception> TicketErrors { get; } = new();

    /// <summary>Runs on every new transport (for example to close it at once).</summary>
    public Action<FakeTransport>? OnTransport { get; set; }

    public FakeTransport Last { get { lock (Transports) return Transports[^1]; } }
    public int TransportCount { get { lock (Transports) return Transports.Count; } }

    private IWebSocketTransport CreateTransport()
    {
        var t = new FakeTransport(Time.GetUtcNow());
        lock (Transports) Transports.Add(t);
        OnTransport?.Invoke(t);
        return t;
    }

    private Task<RealtimeTicket> TicketAsync(IReadOnlyCollection<string> requested, CancellationToken ct)
    {
        TicketRequests.Enqueue((requested.ToList(), Time.GetUtcNow()));
        if (TicketErrors.TryDequeue(out var e)) return Task.FromException<RealtimeTicket>(e);
        var n = Interlocked.Increment(ref _tickets);
        var channels = new List<string> { "user/" + Usr, "feed/" + Usr, "msg/*" };
        var publish = new List<string>();
        foreach (var c in requested)
        {
            var ns = c.Split('/')[0];
            if (ns is not ("list" or "doc" or "dm") || c.Contains("denied")) continue;
            channels.Add(c);
            channels.Add(c + "/*");
            publish.Add(c + (ns switch { "list" => "/presence", "doc" => "/awareness", _ => "/typing" }));
        }
        return Task.FromResult(new RealtimeTicket
        {
            Ticket = "ticket-" + n,
            ConnectTicket = "connect-" + n,
            Endpoint = WsEndpoint,
            HttpEndpoint = HttpEndpoint,
            Channels = channels,
            Publish = publish,
            ExpiresIn = 60,
            ExpiresAt = Time.GetUtcNow().AddSeconds(60).ToString("O"),
        });
    }

    /// <summary>Starts (if needed), waits for the handshake on a new socket and acknowledges it.</summary>
    public async Task<FakeTransport> ConnectAsync(int? connectionTimeoutMs = null, int expectedTransports = 1)
    {
        Client.Start();
        await Eventually(() => TransportCount >= expectedTransports && Last.SentOfType("connection_init").Any(), "connection_init");
        var t = Last;
        var connected = ConnectedCount;
        t.Ack(connectionTimeoutMs);
        await Eventually(() => ConnectedCount > connected && Client.State == RealtimeState.Connected, "connected");
        return t;
    }

    /// <summary>Polls in real time (the client runs on the thread pool).</summary>
    public static async Task Eventually(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(5);
        }
    }

    /// <summary>Advances the fake clock in steps, giving the client a moment between steps, until the condition holds.</summary>
    public async Task AdvanceUntil(Func<bool> condition, string what, TimeSpan step, TimeSpan max)
    {
        var advanced = TimeSpan.Zero;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (advanced > max || DateTime.UtcNow > deadline)
                throw new TimeoutException($"{what} didn't happen within {max} of fake time");
            Time.Advance(step);
            advanced += step;
            await Task.Delay(3);
        }
    }

    /// <summary>Advances the fake clock in steps without expecting anything.</summary>
    public async Task Advance(TimeSpan total, TimeSpan step)
    {
        for (var t = TimeSpan.Zero; t < total; t += step)
        {
            Time.Advance(step);
            await Task.Delay(3);
        }
    }

    public async ValueTask DisposeAsync() => await Client.DisposeAsync();
}
