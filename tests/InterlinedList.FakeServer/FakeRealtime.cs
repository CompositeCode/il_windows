using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer;

/// <summary>
/// A small AWS AppSync Events stand-in (Realtime guide): subprotocol auth header,
/// connection_init/ack, ka, subscribe, publish and data messages.
/// </summary>
public sealed class FakeRealtime
{
    private readonly FakeState _state;
    private readonly ConcurrentDictionary<Guid, Connection> _connections = new();

    public FakeRealtime(FakeState state) => _state = state;

    /// <summary>Tickets issued: ticket string → (user id, channels, publish).</summary>
    public ConcurrentDictionary<string, (string UserId, List<string> Channels, List<string> Publish)> Tickets { get; } = new();

    public int ConnectionCount => _connections.Count;

    public List<(string Channel, string Json)> Published { get; } = new();

    public TimeSpan KeepAlive { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Server event: <c>{type, id?, data}</c> to everyone subscribed to the channel.</summary>
    public void Publish(string channel, string type, object? data, string? id = null)
    {
        var evt = JsonSerializer.Serialize(new { type, id, data }, IlJson.Options);
        lock (Published) Published.Add((channel, evt));
        foreach (var c in _connections.Values) c.Deliver(channel, evt);
    }

    public void PublishToUser(FakeUser user, string type, object? data) => Publish("user/" + user.Usr, type, data);

    /// <summary>Drops every socket (simulates a network change).</summary>
    public void DropAll()
    {
        foreach (var c in _connections.Values) c.Abort();
    }

    public async Task HandleAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        var protocols = ctx.WebSockets.WebSocketRequestedProtocols;
        var header = protocols.FirstOrDefault(p => p.StartsWith("header-", StringComparison.Ordinal));
        if (!protocols.Contains("aws-appsync-event-ws") || header is null) { ctx.Response.StatusCode = 401; return; }
        var json = Encoding.UTF8.GetString(FromBase64Url(header["header-".Length..]));
        using var auth = JsonDocument.Parse(json);
        var connectTicket = auth.RootElement.GetProperty("Authorization").GetString() ?? "";
        var ticket = Tickets.FirstOrDefault(t => "c." + t.Key == connectTicket);
        if (ticket.Key is null) { ctx.Response.StatusCode = 401; return; }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync("aws-appsync-event-ws");
        var conn = new Connection(socket, this);
        _connections[conn.Id] = conn;
        try
        {
            await conn.RunAsync(ctx.RequestAborted);
        }
        finally
        {
            _connections.TryRemove(conn.Id, out _);
        }
    }

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - s.Length % 4) % 4);
        return Convert.FromBase64String(s);
    }

    private sealed class Connection(WebSocket socket, FakeRealtime owner)
    {
        private readonly SemaphoreSlim _send = new(1, 1);
        private readonly ConcurrentDictionary<string, string> _subs = new(); // sub id -> wire channel
        public Guid Id { get; } = Guid.NewGuid();

        public void Abort() => socket.Abort();

        public void Deliver(string channel, string evt)
        {
            var wire = "/" + channel.Replace('_', '-');
            foreach (var (id, sub) in _subs)
            {
                var match = sub == wire || (sub.EndsWith("/*") && wire.StartsWith(sub[..^1], StringComparison.Ordinal));
                if (!match) continue;
                _ = SendAsync(JsonSerializer.Serialize(new { type = "data", id, @event = evt }));
            }
        }

        public async Task RunAsync(CancellationToken ct)
        {
            var buffer = new byte[64 * 1024];
            using var kaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _ = Task.Run(async () =>
            {
                while (!kaCts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), kaCts.Token).ContinueWith(_ => { });
                    if (socket.State == WebSocketState.Open) await SendAsync("{\"type\":\"ka\"}");
                }
            });
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await socket.ReceiveAsync(buffer, ct);
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, r.Count);
                    } while (!r.EndOfMessage);
                    await HandleAsync(Encoding.UTF8.GetString(ms.ToArray()));
                }
            }
            catch (Exception) { }
            finally { kaCts.Cancel(); }
        }

        private async Task HandleAsync(string text)
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();
            var id = root.TryGetProperty("id", out var i) ? i.GetString() : null;
            switch (type)
            {
                case "connection_init":
                    await SendAsync(JsonSerializer.Serialize(new { type = "connection_ack", connectionTimeoutMs = (int)owner.KeepAlive.TotalMilliseconds }));
                    break;
                case "subscribe":
                {
                    var channel = root.GetProperty("channel").GetString()!;
                    var ticket = root.GetProperty("authorization").GetProperty("Authorization").GetString()!;
                    if (!owner.Tickets.TryGetValue(ticket, out var t) || !Allowed(t.Channels, channel))
                    {
                        await SendAsync(JsonSerializer.Serialize(new { type = "subscribe_error", id, errors = new[] { new { errorType = "UnauthorizedException" } } }));
                        break;
                    }
                    _subs[id!] = channel;
                    await SendAsync(JsonSerializer.Serialize(new { type = "subscribe_success", id }));
                    break;
                }
                case "unsubscribe":
                    _subs.TryRemove(id!, out _);
                    await SendAsync(JsonSerializer.Serialize(new { type = "unsubscribe_success", id }));
                    break;
                case "publish":
                {
                    var channel = root.GetProperty("channel").GetString()!;
                    var ticket = root.GetProperty("authorization").GetProperty("Authorization").GetString()!;
                    var real = channel.TrimStart('/').Replace('-', '_');
                    if (!owner.Tickets.TryGetValue(ticket, out var t) || !t.Publish.Contains(real))
                    {
                        await SendAsync(JsonSerializer.Serialize(new { type = "publish_error", id }));
                        break;
                    }
                    foreach (var e in root.GetProperty("events").EnumerateArray())
                    {
                        lock (owner.Published) owner.Published.Add((real, e.GetString()!));
                        foreach (var c in owner._connections.Values) c.Deliver(real, e.GetString()!);
                    }
                    await SendAsync(JsonSerializer.Serialize(new { type = "publish_success", id }));
                    break;
                }
            }
        }

        private static bool Allowed(List<string> channels, string wire)
        {
            var real = wire.TrimStart('/').Replace('-', '_');
            return channels.Contains(real) || channels.Contains(real.TrimEnd('*').TrimEnd('/') + "/*") ||
                   (real.StartsWith("msg/") && channels.Contains("msg/*"));
        }

        private async Task SendAsync(string text)
        {
            await _send.WaitAsync();
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception) { }
            finally { _send.Release(); }
        }
    }
}
