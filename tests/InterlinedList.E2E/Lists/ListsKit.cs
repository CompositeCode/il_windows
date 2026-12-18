using System.Text.Json;
using InterlinedList.Api;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints.Lists;
using InterlinedList.Presentation;
using InterlinedList.Presentation.Auth;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.E2E.Lists;

/// <summary>Shared setup for the Lists tests: users, lists with fields, a second signed-in person.</summary>
internal static class ListsKit
{
    public static ListsStore Store(this TestApp app) => app.State.Store<ListsStore>();

    public static ListsClient Lists(this TestApp app) => app.Get<ListsClient>();

    /// <summary>Starts the app and signs Ada in (optionally on Standard).</summary>
    public static async Task<TestApp> StartAsync(string plan = "free", bool realtime = true)
    {
        var app = await TestApp.StartAsync();
        app.Server.Ada.Plan = plan;
        app.Server.Grace.Plan = "standard";
        await app.SignInAsync(realtime: realtime);
        return app;
    }

    public static Field Text(string key, string label, bool required = false) => new() { Key = key, Label = label, Type = FieldTypes.Text, Required = required };
    public static Field Of(string key, string label, string type, bool required = false) => new() { Key = key, Label = label, Type = type, Required = required };
    public static Field Select(string key, string label, params string[] values) => new()
    {
        Key = key, Label = label, Type = FieldTypes.Select,
        Options = values.Select(v => new FieldOption { Value = v, Label = char.ToUpperInvariant(v[0]) + v[1..] }).ToList(),
    };

    /// <summary>The standard test schema: name (required), status, email, due, points, done.</summary>
    public static List<Field> TaskFields() =>
    [
        Text("name", "Name", required: true),
        Select("status", "Status", "todo", "doing", "done"),
        Of("email", "Email", FieldTypes.Email),
        Of("due", "Due", FieldTypes.Date),
        Of("points", "Points", FieldTypes.Number),
        Of("done", "Done", FieldTypes.Boolean),
    ];

    public static async Task<List> CreateListAsync(this TestApp app, string title = "Tasks", List<Field>? fields = null,
        IEnumerable<object>? rows = null, string? parentId = null, string visibility = "private")
    {
        var f = fields ?? TaskFields();
        for (var i = 0; i < f.Count; i++) f[i].DisplayOrder = i;
        return await app.Lists().CreateListAsync(new ListCreateRequest
        {
            Title = title,
            Fields = f,
            ParentListId = parentId,
            Visibility = visibility,
            InitialRows = rows?.Select(Row).ToList(),
        });
    }

    public static Dictionary<string, JsonElement> Row(object values) =>
        JsonValues.From(values).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    /// <summary>Opens the list page and waits until its realtime channel delivers events.</summary>
    public static async Task<ListDetailViewModel> OpenAsync(this TestApp app, string listId, bool waitForRealtime = true)
    {
        var vm = app.Get<ListDetailViewModel>();
        await vm.OnNavigatedToAsync(listId);
        Assert.Null(vm.ErrorMessage);
        if (waitForRealtime) await WaitForChannelAsync(app.Server, app.Session, "list/" + listId);
        return vm;
    }

    /// <summary>Publishes probe events on a channel until the session receives one (the subscription is live).</summary>
    public static async Task WaitForChannelAsync(FakeServerHost server, AppSession session, string channel)
    {
        var seen = false;
        void Handler(object? s, Realtime.RealtimeEvent e) { if (e.Type == "test.probe" && e.Channel == channel) seen = true; }
        session.RealtimeEvent += Handler;
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!seen)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + channel);
                server.Realtime.Publish(channel, "test.probe", new { });
                await Task.Delay(50);
            }
        }
        finally { session.RealtimeEvent -= Handler; }
    }

    public static RowViewModel RowNamed(this ListDetailViewModel vm, string name) =>
        vm.Rows.First(r => r.ValueOf("name") is { ValueKind: JsonValueKind.String } v && v.GetString() == name);

    public static string? Str(this RowViewModel row, string key) =>
        row.ValueOf(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static IEnumerable<RecordedRequest> Requests(this TestApp app, string method, string pathPrefix) => app.State.RequestsTo(method, pathPrefix);

    /// <summary>Another person signed in to the same fake server, with their own API client (and optionally realtime).</summary>
    public static async Task<OtherUser> SignInOtherAsync(this TestApp app, FakeUser user, bool realtime = false)
    {
        var services = new ServiceCollection();
        services.AddInterlinedList(new ApiOptions { BaseUrl = app.Server.BaseUrl, UserAgent = "InterlinedList-Windows-E2E/1.0", DeviceLabel = "E2E-2" });
        services.AddSingleton<ISecureStore, InMemorySecureStore>();
        services.AddSingleton<IDispatcher, InlineDispatcher>();
        services.AddSingleton<IDialogService, ScriptedDialogs>();
        services.AddSingleton<ILauncher, RecordingLauncher>();
        services.AddSingleton<INotifier, RecordingNotifier>();
        services.AddSingleton<IClipboard, FakeClipboard>();
        services.AddSingleton<IFilePicker, FakeFilePicker>();
        services.AddSingleton<INavigationService, NavigationRecorder>();
        services.AddSingleton<IShareDialogService, RecordingShareDialog>();
        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ShellViewModel>();
        var signIn = provider.GetRequiredService<SignInViewModel>();
        signIn.Email = user.Email;
        signIn.Password = user.Password;
        await signIn.SignInCommand.ExecuteAsync(null);
        if (signIn.ErrorMessage is not null) throw new InvalidOperationException("Sign-in failed: " + signIn.ErrorMessage);
        var session = provider.GetRequiredService<AppSession>();
        if (realtime) await TestApp.Eventually(() => session.RealtimeState == Realtime.RealtimeState.Connected, TimeSpan.FromSeconds(10));
        else await session.StopRealtimeAsync();
        return new OtherUser(provider, user);
    }
}

internal sealed class OtherUser(ServiceProvider services, FakeUser user) : IAsyncDisposable
{
    public FakeUser User { get; } = user;
    public ServiceProvider Services { get; } = services;
    public ListsClient Lists => Services.GetRequiredService<ListsClient>();
    public AppSession Session => Services.GetRequiredService<AppSession>();
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public async ValueTask DisposeAsync()
    {
        await Session.StopRealtimeAsync();
        await Services.DisposeAsync();
    }
}
