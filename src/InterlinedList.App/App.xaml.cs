using InterlinedList.Api;
using InterlinedList.App.Services;
using InterlinedList.Core.Abstractions;
using InterlinedList.Presentation;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Serilog;

namespace InterlinedList.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        Current = this;
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error(e.Exception, "Unobserved task exception");
        UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unhandled exception");
            e.Handled = true;
        };
    }

    public static new App? Current { get; private set; }

    public static IServiceProvider Services { get; private set; } = null!;

    public MainWindow? Window => _window;

    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InterlinedList");

    /// <summary>Matches the Start menu shortcut's AUMID so toasts are attributed to the app (spec §15.2).</summary>
    public const string AppUserModelId = "CompositeCode.InterlinedList";

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { SetCurrentProcessExplicitAppUserModelID(AppUserModelId); } catch (Exception) { }
        Services = ConfigureServices();
        InterlinedList.Presentation.ViewModels.ViewModelBase.ErrorObserved += (vm, e) =>
            Log.Warning("{ViewModel}: {Code} {Status} {Message} (request {RequestId})", vm.GetType().Name, e.Code, (int)e.Status, e.Message, e.RequestId);
        RegisterNotifications();

        _window = new MainWindow();
        _window.Activate();
        await _window.StartAsync();

        var launchArgs = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.StartsWith("interlinedlist:", StringComparison.OrdinalIgnoreCase));
        if (launchArgs is not null) await _window.OpenLinkAsync(launchArgs);
    }

    /// <summary>A second launch was redirected here (protocol link or toast).</summary>
    internal void OnRedirectedActivation(AppActivationArguments e)
    {
        _window?.DispatcherQueue.TryEnqueue(async () =>
        {
            _window.BringToFront();
            string? link = e.Data switch
            {
                Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs p => p.Uri.ToString(),
                Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs l => l.Arguments,
                _ => null,
            };
            var uri = link?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim('"'))
                .FirstOrDefault(a => a.StartsWith("interlinedlist:", StringComparison.OrdinalIgnoreCase));
            if (uri is not null) await _window.OpenLinkAsync(uri);
        });
    }

    private static IServiceProvider ConfigureServices()
    {
        Directory.CreateDirectory(DataFolder);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(DataFolder, "logs", "app-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();

        var options = new ApiOptions
        {
            UserAgent = $"InterlinedList-Windows/{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0"}",
        };
        // UI tests point the app at a local fake API. Release users can't change the server.
        if (Environment.GetEnvironmentVariable("IL_TEST_MODE") == "1" &&
            Environment.GetEnvironmentVariable("IL_API_BASE_URL") is { Length: > 0 } baseUrl)
        {
            options.BaseUrl = new Uri(baseUrl);
        }

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSerilog(dispose: true));
        services.AddInterlinedList(options);
        services.AddSingleton<ISecureStore>(Environment.GetEnvironmentVariable("IL_TEST_MODE") == "1"
            ? new InMemorySecureStore()
            : new CredentialManagerStore());
        services.AddSingleton<IDispatcher, WinUIDispatcher>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ILauncher, Launcher>();
        services.AddSingleton<IClipboard, ClipboardService>();
        services.AddSingleton<INotifier, ToastNotifier>();
        services.AddSingleton<IFilePicker, FilePickerService>();
        services.AddSingleton<FrameNavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<FrameNavigationService>());
        services.AddSingleton<IShareDialogService, ShareDialogService>();
        services.AddSingleton<PowerAndNetworkWatcher>();
        InterlinedList.App.Views.SettingsSections.SettingsAppServices.Register(services);
        return services.BuildServiceProvider();
    }

    private static void RegisterNotifications()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, e) =>
            {
                if (e.Arguments.TryGetValue("route", out var route))
                    Current?._window?.DispatcherQueue.TryEnqueue(async () =>
                    {
                        Current._window.BringToFront();
                        await Current._window.OpenLinkAsync(route);
                    });
            };
            AppNotificationManager.Default.Register();
        }
        catch (Exception e)
        {
            Log.Warning(e, "Toast notifications aren't available");
        }
    }
}
