using System.Net.WebSockets;
using System.Text;

namespace InterlinedList.Realtime;

/// <summary>A text WebSocket. The default wraps <see cref="ClientWebSocket"/>; tests substitute a fake.</summary>
public interface IWebSocketTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri endpoint, IReadOnlyList<string> subprotocols, CancellationToken ct);
    Task SendAsync(string text, CancellationToken ct);
    /// <summary>The next text message, or null when the socket closed.</summary>
    Task<string?> ReceiveAsync(CancellationToken ct);
}

public sealed class ClientWebSocketTransport : IWebSocketTransport
{
    private readonly ClientWebSocket _socket = new();

    public async Task ConnectAsync(Uri endpoint, IReadOnlyList<string> subprotocols, CancellationToken ct)
    {
        foreach (var p in subprotocols) _socket.Options.AddSubProtocol(p);
        _socket.Options.KeepAliveInterval = TimeSpan.Zero; // AppSync sends `ka` messages itself
        await _socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
    }

    public Task SendAsync(string text, CancellationToken ct) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);

    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) { }
        _socket.Dispose();
    }
}
