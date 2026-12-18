using InterlinedList.Presentation.Documents;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace InterlinedList.App.Views.Documents;

/// <summary>
/// The editor bridge over WebView2 (spec §5.7): <c>PostWebMessageAsJson</c> to the editor and
/// <c>WebMessageReceived</c> from it. Only messages from the editor's virtual host are accepted.
/// </summary>
internal sealed class WebView2EditorBridge : IEditorBridge
{
    public const string Host = "app.interlinedlist.local";
    public static readonly string Origin = $"https://{Host}/";

    private readonly WebView2 _view;

    public WebView2EditorBridge(WebView2 view)
    {
        _view = view;
        _view.WebMessageReceived += OnWebMessageReceived;
        _view.CoreWebView2.NavigationStarting += (_, args) =>
        {
            // A reload starts the editor over; wait for its next `ready`.
            if (args.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) IsReady = false;
        };
    }

    public bool IsReady { get; private set; }

    public event EventHandler<EditorMessage>? MessageReceived;

    public Task SendAsync(EditorHostMessage message)
    {
        // PostWebMessageAsJson must run on the UI thread; the view model calls from it.
        if (_view.CoreWebView2 is { } core && IsReady) core.PostWebMessageAsJson(EditorBridgeJson.Serialize(message));
        return Task.CompletedTask;
    }

    public void Detach() => _view.WebMessageReceived -= OnWebMessageReceived;

    private void OnWebMessageReceived(WebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!args.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        var message = EditorBridgeJson.Parse(args.WebMessageAsJson);
        if (message is null) return;
        if (message.Type == "ready") IsReady = true;
        MessageReceived?.Invoke(this, message);
    }
}
