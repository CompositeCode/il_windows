using System.Text.Json;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints.AccountSettings;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Auth;

namespace InterlinedList.E2E.SettingsTests;

/// <summary>Helpers shared by the Settings end-to-end tests.</summary>
internal static class SettingsTestSupport
{
    /// <summary>Starts the app and signs in (without realtime unless asked).</summary>
    public static async Task<TestApp> StartSignedInAsync(string email = "ada@example.com", bool realtime = false)
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync(email, realtime: realtime);
        return app;
    }

    /// <summary>Starts the app signed in as the two-factor user (<c>mfa@example.com</c>, code 123456).</summary>
    public static async Task<TestApp> StartSignedInWithMfaAsync()
    {
        var app = await TestApp.StartAsync();
        var vm = app.Get<SignInViewModel>();
        vm.Email = "mfa@example.com";
        vm.Password = FakeServerHost.AdaPassword;
        await vm.SignInCommand.ExecuteAsync(null);
        vm.Code = FakeServer.Endpoints.AccountSettings.SettingsStore.TotpCode;
        await vm.VerifyCodeCommand.ExecuteAsync(null);
        if (vm.ErrorMessage is not null) throw new InvalidOperationException("Sign-in failed: " + vm.ErrorMessage);
        await app.Session.StopRealtimeAsync();
        return app;
    }

    public static SettingsStore SettingsStore(this TestApp app) => app.State.Store<SettingsStore>();

    public static UserSettingsState StateOf(this TestApp app, FakeUser user) => app.SettingsStore().For(user);

    /// <summary>Resolves a section view model and loads it.</summary>
    public static async Task<T> SectionAsync<T>(this TestApp app) where T : SettingsSectionViewModel
    {
        var vm = app.Get<T>();
        await vm.LoadAsync(force: true);
        Assert.True(vm.IsLoaded, $"{typeof(T).Name} didn't load: {vm.ErrorMessage}");
        return vm;
    }

    /// <summary>The last request to exactly this path.</summary>
    public static RecordedRequest LastRequest(this TestApp app, string method, string path) =>
        app.Requests(method, path).Last();

    /// <summary>Requests to exactly this path (RequestsTo matches by prefix).</summary>
    public static IEnumerable<RecordedRequest> Requests(this TestApp app, string method, string path) =>
        app.State.RequestsTo(method, path).Where(r => r.Path == path);

    public static JsonElement Body(this RecordedRequest request)
    {
        Assert.NotNull(request.Body);
        using var doc = JsonDocument.Parse(request.Body!);
        return doc.RootElement.Clone();
    }

    public static bool Shown(this TestApp app, string text)
    {
        lock (app.Dialogs.Shown) return app.Dialogs.Shown.Any(s => s.Contains(text, StringComparison.Ordinal));
    }
}
