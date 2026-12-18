using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.FakeServer.Endpoints.Messages;
using InterlinedList.Presentation.Messages;

namespace InterlinedList.E2E.Messages;

/// <summary>Helpers for the Messages tests: act as another person over HTTP, open view models.</summary>
internal static class MessagesKit
{
    public static MessageStore Messages(this TestApp app) => app.Server.Store();

    /// <summary>Sends a request as <paramref name="user"/> straight to the fake API (another device or person).</summary>
    public static async Task<JsonElement> SendAsAsync(this TestApp app, FakeUser user, HttpMethod method, string path, object? body = null,
        string? ifMatch = null)
    {
        var token = app.State.IssueToken(user);
        using var http = new HttpClient { BaseAddress = app.Server.BaseUrl };
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
        if (method == HttpMethod.Post && path == "/v1/messages") request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType(), IlJson.Options), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{method} {path} → {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Posts a message as someone else (fires the same realtime hints as the app's posts).</summary>
    public static async Task<Message> PostAsAsync(this TestApp app, FakeUser user, string content, string visibility = "public",
        string kind = "post", string? parentId = null, string? subjectId = null)
    {
        var json = await app.SendAsAsync(user, HttpMethod.Post, "/v1/messages", new Dictionary<string, object?>
        {
            ["content"] = content,
            ["visibility"] = visibility,
            ["kind"] = kind,
            ["parent_id"] = parentId,
            ["subject_id"] = subjectId,
        });
        return IlJson.Deserialize<Message>(json)!;
    }

    /// <summary>The home timeline, loaded the way the Home page loads it.</summary>
    public static async Task<TimelineViewModel> OpenTimelineAsync(this TestApp app)
    {
        var timeline = app.Get<TimelineViewModel>();
        timeline.Composer.AutosaveDelay = TimeSpan.FromHours(1);
        timeline.Composer.PreviewDelay = TimeSpan.FromMilliseconds(20);
        await timeline.OnNavigatedToAsync(null);
        Assert.Null(timeline.ErrorMessage);
        return timeline;
    }

    /// <summary>A composer as the Compose page opens it.</summary>
    public static async Task<ComposerViewModel> OpenComposerAsync(this TestApp app, ComposeParameter? parameter = null, bool autosave = false)
    {
        var composer = app.Get<ComposerViewModel>();
        composer.AutosaveDelay = autosave ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromHours(1);
        composer.PreviewDelay = TimeSpan.FromMilliseconds(20);
        await composer.OnNavigatedToAsync(parameter);
        return composer;
    }

    public static async Task<Message> PostAsync(this ComposerViewModel composer, string text)
    {
        composer.Text = text;
        Assert.True(composer.PostCommand.CanExecute(null), composer.GateMessage ?? composer.ValidationMessage ?? "Post is disabled");
        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        return composer.LastPosted!;
    }

    /// <summary>The app's own compose requests (not those made by other people in the test).</summary>
    public static IEnumerable<RecordedRequest> AdaPosts(this TestApp app) =>
        app.State.RequestsTo("POST", "/v1/messages").Where(r => r.Path == "/v1/messages" && r.UserId == app.Server.Ada.Id);

    public static FakeMessage Stored(this TestApp app, string id) => app.Messages().Get(id) ?? throw new InvalidOperationException("No message " + id);
}
