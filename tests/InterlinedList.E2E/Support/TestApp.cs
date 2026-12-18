using InterlinedList.Api;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.FakeServer;
using InterlinedList.Presentation;
using InterlinedList.Presentation.Auth;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using InterlinedList.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.E2E.Support;

/// <summary>
/// The app's real view models, API client and realtime client, wired to an in-process fake
/// InterlinedList over real HTTP and WebSockets, with scripted platform services.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    private TestApp(FakeServerHost server, ServiceProvider services)
    {
        Server = server;
        Services = services;
    }

    public FakeServerHost Server { get; }
    public ServiceProvider Services { get; }
    public FakeState State => Server.State;

    public ScriptedDialogs Dialogs => (ScriptedDialogs)Services.GetRequiredService<IDialogService>();
    public RecordingLauncher Launcher => (RecordingLauncher)Services.GetRequiredService<ILauncher>();
    public RecordingNotifier Notifier => (RecordingNotifier)Services.GetRequiredService<INotifier>();
    public FakeClipboard Clipboard => (FakeClipboard)Services.GetRequiredService<IClipboard>();
    public FakeFilePicker Files => (FakeFilePicker)Services.GetRequiredService<IFilePicker>();
    public NavigationRecorder Navigation => (NavigationRecorder)Services.GetRequiredService<INavigationService>();
    public RecordingShareDialog ShareDialog => (RecordingShareDialog)Services.GetRequiredService<IShareDialogService>();
    public AppSession Session => Get<AppSession>();
    public ApiClient Api => Get<ApiClient>();

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public static async Task<TestApp> StartAsync(Action<IServiceCollection>? configure = null)
    {
        var server = await FakeServerHost.StartAsync();
        var services = new ServiceCollection();
        services.AddInterlinedList(new ApiOptions { BaseUrl = server.BaseUrl, UserAgent = "InterlinedList-Windows-E2E/1.0", DeviceLabel = "E2E" });
        services.AddSingleton<ISecureStore, InMemorySecureStore>();
        services.AddSingleton<IDispatcher, InlineDispatcher>();
        services.AddSingleton<IDialogService, ScriptedDialogs>();
        services.AddSingleton<ILauncher, RecordingLauncher>();
        services.AddSingleton<INotifier, RecordingNotifier>();
        services.AddSingleton<IClipboard, FakeClipboard>();
        services.AddSingleton<IFilePicker, FakeFilePicker>();
        services.AddSingleton<INavigationService, NavigationRecorder>();
        services.AddSingleton<IShareDialogService, RecordingShareDialog>();
        configure?.Invoke(services);
        var app = new TestApp(server, services.BuildServiceProvider());
        // The real app creates the shell first; it owns session-ended handling.
        app.Get<ShellViewModel>();
        return app;
    }

    /// <summary>Signs in through the real sign-in view model.</summary>
    public async Task SignInAsync(string email = "ada@example.com", string password = FakeServerHost.AdaPassword, bool realtime = true)
    {
        var vm = Get<SignInViewModel>();
        vm.Email = email;
        vm.Password = password;
        await vm.SignInCommand.ExecuteAsync(null);
        if (vm.ErrorMessage is not null) throw new InvalidOperationException("Sign-in failed: " + vm.ErrorMessage);
        if (realtime) await WaitForRealtimeAsync();
        else await Session.StopRealtimeAsync();
    }

    public async Task WaitForRealtimeAsync(TimeSpan? timeout = null)
    {
        await Eventually(() => Session.RealtimeState == RealtimeState.Connected, timeout ?? TimeSpan.FromSeconds(10), "realtime to connect");
    }

    /// <summary>Polls a condition (for realtime-driven updates).</summary>
    public static async Task Eventually(Func<bool> condition, TimeSpan? timeout = null, string? what = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + (what ?? "condition"));
            await Task.Delay(25);
        }
    }

    public static async Task Eventually(Func<Task<bool>> condition, TimeSpan? timeout = null, string? what = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + (what ?? "condition"));
            await Task.Delay(25);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Session.StopRealtimeAsync();
        await Services.DisposeAsync();
        await Server.DisposeAsync();
    }
}
