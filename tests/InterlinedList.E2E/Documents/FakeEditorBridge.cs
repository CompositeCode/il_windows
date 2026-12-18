using InterlinedList.FakeServer.Endpoints.Documents;
using InterlinedList.Presentation.Documents;

namespace InterlinedList.E2E.Documents;

/// <summary>
/// Stands in for the WebView2 editor: keeps a real Yjs document (YDotNet), so typing produces
/// real v1 updates and forwarded remote updates really apply.
/// </summary>
public sealed class FakeEditorBridge : IEditorBridge, IDisposable
{
    private readonly object _gate = new();
    private YjsPeer? _doc;

    public FakeEditorBridge(bool ready = true, long client = 424242)
    {
        IsReady = ready;
        Client = client;
    }

    public bool IsReady { get; private set; }
    public long Client { get; }
    public event EventHandler<EditorMessage>? MessageReceived;
    public List<EditorHostMessage> Sent { get; } = new();

    public EditorLoad? Loaded => Of<EditorLoad>().LastOrDefault();
    public IReadOnlyList<T> Of<T>() where T : EditorHostMessage
    {
        lock (Sent) return Sent.OfType<T>().ToList();
    }

    public Task SendAsync(EditorHostMessage message)
    {
        lock (Sent) Sent.Add(message);
        switch (message)
        {
            case EditorLoad load:
                lock (_gate)
                {
                    _doc?.Dispose();
                    _doc = new YjsPeer(Convert.FromBase64String(load.State));
                }
                Raise(EditorMessage.Loaded(load.DocId, Client));
                break;
            case EditorApplyRemoteUpdate remote:
                lock (_gate) _doc?.Apply(Convert.FromBase64String(remote.Update));
                break;
        }
        return Task.CompletedTask;
    }

    /// <summary>The editor finished loading its page.</summary>
    public void SayReady(string schemaVersion = DocStore.DefaultSchemaVersion)
    {
        IsReady = true;
        Raise(EditorMessage.Ready(schemaVersion));
    }

    /// <summary>Types at the end of the first paragraph; the update goes to the app.</summary>
    public byte[] Type(string text)
    {
        byte[] update;
        lock (_gate) update = (_doc ?? throw new InvalidOperationException("Not loaded.")).TypeInFirstParagraph(text);
        Raise(EditorMessage.LocalUpdate(update));
        return update;
    }

    public byte[] AddParagraph(string text)
    {
        byte[] update;
        lock (_gate) update = (_doc ?? throw new InvalidOperationException("Not loaded.")).AddParagraph(text);
        Raise(EditorMessage.LocalUpdate(update));
        return update;
    }

    public string Text
    {
        get
        {
            lock (_gate) return _doc?.Text ?? "";
        }
    }

    public void Raise(EditorMessage message) => MessageReceived?.Invoke(this, message);

    public void Dispose()
    {
        lock (_gate) _doc?.Dispose();
    }
}
