using System.Net.Http.Headers;
using System.Text;
using InterlinedList.Api.Clients;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints.Documents;
using InterlinedList.Presentation.Documents;

namespace InterlinedList.E2E.Documents;

/// <summary>Helpers for the Documents end-to-end tests.</summary>
internal static class DocumentsKit
{
    public static DocStore Docs(this TestApp app) => app.State.Store<DocStore>();

    public static DocumentsClient Client(this TestApp app) => app.Get<DocumentsClient>();

    /// <summary>Puts a document straight into the fake server (e.g. someone else's, shared with Ada).</summary>
    public static FakeDoc Seed(this TestApp app, FakeUser owner, string title, string markdown = "", string visibility = "private",
        params (FakeUser User, string Role)[] grants)
    {
        var store = app.Docs();
        var doc = new FakeDoc
        {
            Id = FakeIds.New("d_"),
            OwnerId = owner.Id,
            Title = title,
            Markdown = markdown,
            Visibility = visibility,
            Yjs = YjsDocument.FromMarkdown(markdown),
        };
        foreach (var (user, role) in grants) doc.Grants[user.Id] = role;
        lock (store.Gate)
        {
            if (!doc.Yjs.IsEmpty) doc.Watermark = store.NextWatermark();
            store.Docs[doc.Id] = doc;
        }
        return doc;
    }

    /// <summary>Opens the editor on a document with a fake bridge, and waits for the doc channel when live.</summary>
    public static async Task<(DocumentEditorViewModel Editor, FakeEditorBridge Bridge)> OpenEditorAsync(this TestApp app, string documentId,
        bool waitForChannel = true)
    {
        app.Get<EditorBundleInfo>().SchemaVersion ??= DocStore.DefaultSchemaVersion;
        var editor = app.Get<DocumentEditorViewModel>();
        editor.InitialRetryDelay = TimeSpan.FromMilliseconds(50);
        editor.AutoSaveDelay = null;
        var bridge = new FakeEditorBridge();
        await editor.AttachBridgeAsync(bridge);
        await editor.OnNavigatedToAsync(documentId);
        if (editor.Mode == EditorMode.Live && waitForChannel && app.Session.Realtime is { } rt)
        {
            await TestApp.Eventually(() => rt.PublishableChannels.Contains($"doc/{documentId}/awareness"), TimeSpan.FromSeconds(5), "the doc channel");
            await Task.Delay(150); // the subscribe message follows the ticket
        }
        return (editor, bridge);
    }

    /// <summary>Another person sends a Yjs update through the HTTP API (as their own editor would).</summary>
    public static async Task PostUpdateAsAsync(this TestApp app, FakeUser user, string documentId, byte[] update)
    {
        var token = app.State.IssueToken(user);
        using var http = new HttpClient { BaseAddress = app.Server.BaseUrl };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/documents/{documentId}/updates")
        {
            Content = new ByteArrayContent(update) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Another person writes Markdown (as a Markdown-mode client would).</summary>
    public static async Task PutContentAsAsync(this TestApp app, FakeUser user, string documentId, string markdown)
    {
        var token = app.State.IssueToken(user);
        using var http = new HttpClient { BaseAddress = app.Server.BaseUrl };
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/v1/documents/{documentId}/content")
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { markdown }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
        request.Headers.TryAddWithoutValidation("If-Match", "*");
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    public static int Count(this TestApp app, string method, string path) =>
        app.State.Requests.Count(r => r.Method == method && r.Path == path);
}
