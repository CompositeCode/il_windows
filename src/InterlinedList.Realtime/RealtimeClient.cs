using System.Diagnostics;
using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InterlinedList.Realtime;

public enum RealtimeState { Stopped, Connecting, Connected, Reconnecting, Ended }

/// <summary>One event from the socket: <c>{type, id?, data?}</c>, with the subscription's channel.</summary>
public sealed record RealtimeEvent(string Channel, string Type, string? Id, JsonElement Data, JsonElement Raw);

/// <summary>
/// The InterlinedList realtime connection: AWS AppSync Events over one WebSocket per app
/// (Realtime guide, <c>/v1/asyncapi.json</c>). Events are hints; listeners re-fetch over REST and
/// catch up on <see cref="Connected"/>.
/// </summary>
public sealed class RealtimeClient : IAsyncDisposable
{
    private static readonly TimeSpan RefreshLead = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MinBackoff = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
    public const int PublishesPerMinute = 120;

    private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task<RealtimeTicket>> _ticketSource;
    private readonly Func<IWebSocketTransport> _transportFactory;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _wanted = new(StringComparer.Ordinal); // channel -> refcount
    private readonly Dictionary<string, string> _subscriptions = new(StringComparer.Ordinal); // sub id -> channel
    private readonly HashSet<string> _subscribed = new(StringComparer.Ordinal);
    private readonly Queue<long> _publishTimes = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Random _jitter = new();

    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private IWebSocketTransport? _transport;
    private RealtimeTicket? _ticket;
    private string? _httpHost;
    private int _subCounter;
    private volatile bool _acknowledged;
    private TaskCompletionSource _reconnectSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RealtimeClient(
        Func<IReadOnlyCollection<string>, CancellationToken, Task<RealtimeTicket>> ticketSource,
        Func<IWebSocketTransport>? transportFactory = null,
        TimeProvider? time = null,
        ILogger<RealtimeClient>? log = null)
    {
        _ticketSource = ticketSource;
        _transportFactory = transportFactory ?? (() => new ClientWebSocketTransport());
        _time = time ?? TimeProvider.System;
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    public RealtimeState State { get; private set; } = RealtimeState.Stopped;

    /// <summary>The user id (<c>usr_…</c>) from the first ticket's <c>user/{usr}</c> channel.</summary>
    public string? UserChannelId { get; private set; }

    public event EventHandler<RealtimeEvent>? EventReceived;

    /// <summary>Raised after every connect and reconnect: catch up over REST now.</summary>
    public event EventHandler? Connected;

    public event EventHandler<RealtimeState>? StateChanged;

    /// <summary><c>session.revoked</c> or a refused ticket: realtime has ended for this session.</summary>
    public event EventHandler<SessionRevokedEventArgs>? SessionEnded;

    public IReadOnlyCollection<string> GrantedChannels => _ticket?.Channels ?? (IReadOnlyCollection<string>)Array.Empty<string>();

    public IReadOnlyCollection<string> PublishableChannels => _ticket?.Publish ?? (IReadOnlyCollection<string>)Array.Empty<string>();

    public void Start()
    {
        lock (_gate)
        {
            if (_runTask is { IsCompleted: false }) return;
            _runCts = new CancellationTokenSource();
            var token = _runCts.Token;
            _runTask = Task.Run(() => RunAsync(token), token);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? run;
        lock (_gate)
        {
            cts = _runCts;
            run = _runTask;
            _runCts = null;
            _runTask = null;
        }
        if (cts is null) return;
        await cts.CancelAsync().ConfigureAwait(false);
        try { if (run is not null) await run.ConfigureAwait(false); } catch (OperationCanceledException) { }
        cts.Dispose();
        SetState(RealtimeState.Stopped);
    }

    /// <summary>
    /// Ask to receive a list, doc or dm channel (<c>list/l_…</c>), or a message on screen
    /// (<c>msg/m_…</c>, granted by every ticket's <c>msg/*</c>). Dispose the result when the
    /// surface closes. <c>user</c> and <c>feed</c> are always included.
    /// </summary>
    public IDisposable Track(string channel)
    {
        bool added;
        lock (_gate)
        {
            _wanted[channel] = _wanted.GetValueOrDefault(channel) + 1;
            added = _wanted[channel] == 1;
        }
        if (added) RequestResubscribe();
        return new Tracking(this, channel);
    }

    private void Untrack(string channel)
    {
        lock (_gate)
        {
            if (!_wanted.TryGetValue(channel, out var n)) return;
            if (n <= 1) _wanted.Remove(channel); else _wanted[channel] = n - 1;
        }
    }

    /// <summary>Call after sleep/resume or a network change: the socket is assumed dead.</summary>
    public void ForceReconnect() => _reconnectSignal.TrySetResult();

    /// <summary>
    /// Publish a client event to a sub-channel in the ticket's <c>publish</c> list. Lossy: returns
    /// false (and sends nothing) when disconnected, not allowed, or over 120 a minute.
    /// </summary>
    public async Task<bool> PublishAsync(string channel, object evt, CancellationToken ct = default)
    {
        var transport = _transport;
        var ticket = _ticket;
        if (State != RealtimeState.Connected || transport is null || ticket is null) return false;
        if (!ticket.Publish.Contains(channel)) return false;
        lock (_publishTimes)
        {
            var now = _time.GetTimestamp();
            while (_publishTimes.Count > 0 && _time.GetElapsedTime(_publishTimes.Peek(), now) > TimeSpan.FromMinutes(1))
                _publishTimes.Dequeue();
            if (_publishTimes.Count >= PublishesPerMinute) return false;
            _publishTimes.Enqueue(now);
        }
        var message = new
        {
            type = "publish",
            id = "p" + Interlocked.Increment(ref _subCounter),
            channel = WireName(channel),
            events = new[] { evt is string s ? s : JsonSerializer.Serialize(evt, IlJson.Options) },
            authorization = new Dictionary<string, string> { ["host"] = _httpHost ?? "", ["Authorization"] = ticket.Ticket },
        };
        try
        {
            await SendAsync(transport, message, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogDebug(e, "Publish failed");
            return false;
        }
    }

    // ── Wire names: `_` → `-`, leading `/` (Realtime guide) ──

    public static string WireName(string channel) => "/" + channel.TrimStart('/').Replace('_', '-');

    public static string FromWireName(string wire) => wire.TrimStart('/').Replace('-', '_');

    // ── Loop ──

    private async Task RunAsync(CancellationToken ct)
    {
        var backoff = MinBackoff;
        var handshakeFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            // ConnectAndServeAsync only ends by throwing, so it records the ack in a field.
            _acknowledged = false;
            try
            {
                SetState(State == RealtimeState.Stopped ? RealtimeState.Connecting : RealtimeState.Reconnecting);
                await ConnectAndServeAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (RealtimeEndedException e)
            {
                _log.LogInformation("Realtime ended: {Reason}", e.Reason);
                SetState(RealtimeState.Ended);
                SessionEnded?.Invoke(this, new SessionRevokedEventArgs(e.Reason, e.Scope));
                break;
            }
            catch (Exception e)
            {
                _log.LogInformation(e, "Realtime connection lost");
            }
            finally
            {
                var t = _transport;
                _transport = null;
                if (t is not null) await t.DisposeAsync().ConfigureAwait(false);
                lock (_gate) { _subscribed.Clear(); _subscriptions.Clear(); }
            }

            if (ct.IsCancellationRequested) break;
            if (_acknowledged) { backoff = MinBackoff; handshakeFailures = 0; }
            else if (++handshakeFailures >= 6)
            {
                // Stop hammering for tickets; a ForceReconnect (resume, network change) restarts.
                SetState(RealtimeState.Reconnecting);
                await WaitForSignalAsync(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                handshakeFailures = 0;
                continue;
            }

            SetState(RealtimeState.Reconnecting);
            var delay = backoff + TimeSpan.FromMilliseconds(_jitter.Next(0, (int)Math.Max(1, backoff.TotalMilliseconds / 2)));
            await WaitForSignalAsync(delay, ct).ConfigureAwait(false);
            backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, backoff.Ticks * 2));
        }
    }

    private async Task WaitForSignalAsync(TimeSpan delay, CancellationToken ct)
    {
        var signal = _reconnectSignal.Task;
        try
        {
            await Task.WhenAny(signal, Task.Delay(delay, _time, ct)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        if (signal.IsCompleted) _reconnectSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task ConnectAndServeAsync(CancellationToken ct)
    {
        var ticket = await GetTicketAsync(ct).ConfigureAwait(false);
        if (ticket.Endpoint is null || ticket.HttpEndpoint is null)
            throw new InvalidOperationException("The realtime ticket has no endpoint.");
        _httpHost = new Uri(ticket.HttpEndpoint).Authority;
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["host"] = _httpHost,
            ["Authorization"] = ticket.ConnectTicket,
        }));

        var transport = _transportFactory();
        _transport = transport;
        await transport.ConnectAsync(new Uri(ticket.Endpoint), ["aws-appsync-event-ws", "header-" + header], ct).ConfigureAwait(false);
        await SendAsync(transport, new { type = "connection_init" }, ct).ConfigureAwait(false);

        var ackTimeout = TimeSpan.FromSeconds(15);
        var keepAlive = TimeSpan.FromMinutes(5);
        var acknowledged = false;

        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var refreshAt = _time.GetTimestamp();
        var ticketLifetime = TimeSpan.FromSeconds(Math.Max(1, ticket.ExpiresIn));
        var lastMessage = _time.GetTimestamp();

        while (true)
        {
            var receive = transport.ReceiveAsync(loopCts.Token);
            while (true)
            {
                var limit = acknowledged ? keepAlive : ackTimeout;
                var remaining = limit - _time.GetElapsedTime(lastMessage);
                var untilRefresh = ticketLifetime - RefreshLead - _time.GetElapsedTime(refreshAt);
                var wait = TimeSpan.FromTicks(Math.Max(0, Math.Min(remaining.Ticks, acknowledged ? untilRefresh.Ticks : remaining.Ticks)));
                var signal = _reconnectSignal.Task;
                // Before the ack, a Track() waits: the ack subscribes to everything wanted anyway.
                var resub = acknowledged ? _resubscribeSignal.Task : Task.Delay(Timeout.Infinite, loopCts.Token);
                var timer = Task.Delay(wait, _time, loopCts.Token);
                var done = await Task.WhenAny(receive, timer, signal, resub).ConfigureAwait(false);

                if (done == signal)
                {
                    _reconnectSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    throw new IOException("Reconnect requested.");
                }
                if (done == resub && acknowledged)
                {
                    _resubscribeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    await SyncSubscriptionsAsync(transport, refreshTicket: true, loopCts.Token).ConfigureAwait(false);
                    continue;
                }
                if (done == timer)
                {
                    if (_time.GetElapsedTime(lastMessage) >= limit)
                        throw new IOException(acknowledged ? "Keep-alive timeout." : "No connection_ack.");
                    if (acknowledged && _time.GetElapsedTime(refreshAt) >= ticketLifetime - RefreshLead)
                    {
                        // Refresh while the socket stays open; the pending receive keeps running.
                        var fresh = await RefreshTicketAsync(loopCts.Token).ConfigureAwait(false);
                        if (fresh is not null)
                        {
                            refreshAt = _time.GetTimestamp();
                            ticketLifetime = TimeSpan.FromSeconds(Math.Max(1, fresh.ExpiresIn));
                        }
                        else
                        {
                            // Retry in about 10 seconds.
                            refreshAt = _time.GetTimestamp() - _time.TimestampFrequency * (long)Math.Max(0, (ticketLifetime - RefreshLead - TimeSpan.FromSeconds(10)).TotalSeconds);
                        }
                    }
                    continue;
                }
                break; // receive completed
            }

            var text = await receive.ConfigureAwait(false);
            if (text is null) throw new IOException("Socket closed.");
            lastMessage = _time.GetTimestamp();

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "connection_ack":
                    acknowledged = true;
                    _acknowledged = true;
                    if (root.TryGetProperty("connectionTimeoutMs", out var ms) && ms.TryGetInt32(out var msv))
                        keepAlive = TimeSpan.FromMilliseconds(msv);
                    refreshAt = _time.GetTimestamp();
                    await SyncSubscriptionsAsync(transport, refreshTicket: false, loopCts.Token).ConfigureAwait(false);
                    SetState(RealtimeState.Connected);
                    Connected?.Invoke(this, EventArgs.Empty);
                    break;
                case "ka":
                    break;
                case "data":
                    Dispatch(root);
                    break;
                case "subscribe_error":
                    _log.LogWarning("subscribe_error: {Message}", text);
                    break;
                case "connection_error":
                case "error":
                    throw new IOException("Realtime error: " + text);
            }
        }
    }

    private TaskCompletionSource _resubscribeSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void RequestResubscribe() => _resubscribeSignal.TrySetResult();

    private async Task<RealtimeTicket> GetTicketAsync(CancellationToken ct)
    {
        List<string> wanted;
        lock (_gate) wanted = _wanted.Keys.Where(c => !IsMessageChannel(c)).ToList();
        RealtimeTicket ticket;
        try
        {
            ticket = await _ticketSource(wanted, ct).ConfigureAwait(false);
        }
        catch (Core.Errors.ApiException e) when (e.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            throw new RealtimeEndedException(e.Code, "all");
        }
        _ticket = ticket;
        UserChannelId ??= ticket.Channels.FirstOrDefault(c => c.StartsWith("user/", StringComparison.Ordinal))?["user/".Length..];
        return ticket;
    }

    private async Task<RealtimeTicket?> RefreshTicketAsync(CancellationToken ct)
    {
        try
        {
            return await GetTicketAsync(ct).ConfigureAwait(false);
        }
        catch (RealtimeEndedException e)
        {
            SetState(RealtimeState.Ended);
            SessionEnded?.Invoke(this, new SessionRevokedEventArgs(e.Reason, e.Scope));
            _runCts?.Cancel();
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogInformation(e, "Ticket refresh failed; retrying soon");
            return null;
        }
    }

    /// <summary>Subscribe to every channel the ticket grants that we want and haven't subscribed.</summary>
    private async Task SyncSubscriptionsAsync(IWebSocketTransport transport, bool refreshTicket, CancellationToken ct)
    {
        List<string> wanted;
        lock (_gate) wanted = _wanted.Keys.ToList();
        if (refreshTicket)
        {
            var granted = _ticket?.Channels ?? [];
            if (wanted.Any(w => !IsGranted(granted, w)))
                await RefreshTicketAsync(ct).ConfigureAwait(false);
        }
        var ticket = _ticket!;
        var targets = new List<string>();
        foreach (var c in ticket.Channels)
        {
            // Wildcards aren't subscribed as such: `{ns}/{id}/*` is added next to its base channel
            // below, and `msg/*` only permits subscribing to the messages on screen.
            if (c.EndsWith("/*", StringComparison.Ordinal)) continue;
            var ns = c.Split('/')[0];
            // list/doc/dm: subscribe to `{ns}/{id}/*` too, to get presence, awareness and typing.
            targets.Add(c);
            if (ns is "list" or "doc" or "dm" && ticket.Channels.Contains(c + "/*")) targets.Add(c + "/*");
        }
        // Tracked `msg/{id}` channels, which the ticket grants through `msg/*`.
        targets.AddRange(wanted.Where(w => IsMessageChannel(w) && ticket.Channels.Contains("msg/*")));

        foreach (var channel in targets)
        {
            lock (_gate) if (!_subscribed.Add(channel)) continue;
            var id = "s" + Interlocked.Increment(ref _subCounter);
            lock (_gate) _subscriptions[id] = channel;
            await SendAsync(transport, new
            {
                type = "subscribe",
                id,
                channel = WireName(channel),
                authorization = new Dictionary<string, string> { ["host"] = _httpHost ?? "", ["Authorization"] = ticket.Ticket },
            }, ct).ConfigureAwait(false);
        }
    }

    private static bool IsMessageChannel(string channel) =>
        channel.StartsWith("msg/", StringComparison.Ordinal) && channel != "msg/*";

    private static bool IsGranted(IReadOnlyCollection<string> granted, string channel) =>
        granted.Contains(channel) || (IsMessageChannel(channel) && granted.Contains("msg/*"));

    private void Dispatch(JsonElement root)
    {
        var subId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        string channel;
        lock (_gate) channel = subId is not null && _subscriptions.TryGetValue(subId, out var c) ? c : "";
        if (!root.TryGetProperty("event", out var evtEl)) return;
        var json = evtEl.ValueKind == JsonValueKind.String ? evtEl.GetString() : evtEl.GetRawText();
        if (string.IsNullOrEmpty(json)) return;
        using var evtDoc = JsonDocument.Parse(json);
        var evt = evtDoc.RootElement.Clone();
        var type = evt.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
        var data = evt.TryGetProperty("data", out var dEl) ? dEl : evt;
        var id = evt.TryGetProperty("id", out var eid) && eid.ValueKind == JsonValueKind.String ? eid.GetString() : null;

        if (type == "session.revoked")
        {
            var reason = data.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
            var scope = data.TryGetProperty("scope", out var s) ? s.GetString() ?? "all" : "all";
            SessionEnded?.Invoke(this, new SessionRevokedEventArgs(reason, scope));
            SetState(RealtimeState.Ended);
            _runCts?.Cancel();
            return;
        }

        try
        {
            EventReceived?.Invoke(this, new RealtimeEvent(channel.TrimEnd('*').TrimEnd('/'), type, id, data, evt));
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "A realtime listener failed for {Type}", type);
        }
    }

    private async Task SendAsync(IWebSocketTransport transport, object message, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(message, IlJson.Options);
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try { await transport.SendAsync(json, ct).ConfigureAwait(false); }
        finally { _sendGate.Release(); }
    }

    private void SetState(RealtimeState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, state);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class Tracking(RealtimeClient owner, string channel) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Untrack(channel);
        }
    }
}

public sealed class SessionRevokedEventArgs(string reason, string scope) : EventArgs
{
    /// <summary><c>lapsed</c>, <c>suspended</c>, <c>banned</c>, <c>deleted</c>, <c>signed_out</c>, or an error code.</summary>
    public string Reason { get; } = reason;
    /// <summary><c>all</c> or <c>devices</c>.</summary>
    public string Scope { get; } = scope;
}

internal sealed class RealtimeEndedException(string reason, string scope) : Exception(reason)
{
    public string Reason { get; } = reason;
    public string Scope { get; } = scope;
}
