using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Auth;
using InterlinedList.Core.Abstractions;
using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Serilog;

namespace InterlinedList.App.Views.SettingsSections;

/// <summary>
/// Windows implementations of the Settings platform pieces. <c>App.ConfigureServices</c> calls
/// <see cref="Register"/> after <c>AddInterlinedList</c> so these replace the headless defaults.
/// </summary>
public static class SettingsAppServices
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<IAppPreferences, AppPreferencesStore>();
        services.AddSingleton<IAppMaintenance, AppMaintenance>();
    }

    /// <summary>
    /// Applies the SubstratalApps <c>theme</c> (<c>light</c>/<c>dark</c>/<c>system</c>) to the
    /// main window's content. The Settings page calls this when settings load or change.
    /// </summary>
    public static void ApplyTheme(string? theme)
    {
        if (App.Current?.Window?.Content is not FrameworkElement root) return;
        root.RequestedTheme = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }
}

/// <summary>
/// Client-only preferences in <c>%LOCALAPPDATA%\InterlinedList\app-preferences.json</c>.
/// "Start with Windows" is the <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> value
/// <c>InterlinedList</c>, which the MSI removes on uninstall (spec §15.3).
/// </summary>
public sealed class AppPreferencesStore : IAppPreferences
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "InterlinedList";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private Model _model;

    public AppPreferencesStore() : this(Path.Combine(App.DataFolder, "app-preferences.json")) { }

    public AppPreferencesStore(string path)
    {
        _path = path;
        _model = Load(path);
    }

    public event EventHandler? Changed;

    public bool KeepRunningInNotificationArea
    {
        get { lock (_gate) return _model.KeepRunningInNotificationArea; }
        set
        {
            lock (_gate)
            {
                if (_model.KeepRunningInNotificationArea == value) return;
                _model.KeepRunningInNotificationArea = value;
                Save();
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The Run value is the source of truth, so a change made elsewhere shows correctly.</summary>
    public bool StartWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return key?.GetValue(RunValueName) is string;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                lock (_gate) return _model.StartWithWindows;
            }
        }
        set
        {
            if (StartWithWindows == value) return;
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
                if (value)
                {
                    var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "InterlinedList.exe");
                    // Started at sign-in: open minimised to the notification area when that's on.
                    key.SetValue(RunValueName, $"\"{exe}\" --background", RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Log.Warning(e, "Couldn't change the Start with Windows entry");
                return;
            }
            lock (_gate)
            {
                _model.StartWithWindows = value;
                Save();
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Removes the Run value (used when removing local data).</summary>
    public static void RemoveRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Warning(e, "Couldn't remove the Start with Windows entry");
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_model, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Couldn't save app preferences");
        }
    }

    private static Model Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Model>(File.ReadAllText(path), Json) ?? new Model();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Couldn't read app preferences; using defaults");
        }
        return new Model();
    }

    private sealed class Model
    {
        [JsonPropertyName("keep_running_in_notification_area")]
        public bool KeepRunningInNotificationArea { get; set; }

        [JsonPropertyName("start_with_windows")]
        public bool StartWithWindows { get; set; }
    }
}

/// <summary>Cache, logs and local-data removal for Settings → App (spec §10.10, §15.3).</summary>
public sealed class AppMaintenance(ISecureStore secureStore) : IAppMaintenance
{
    public string Version { get; } = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    public string LogsFolder { get; } = Path.Combine(App.DataFolder, "logs");

    private static string AccountsFolder => Path.Combine(App.DataFolder, "accounts");

    public Task ClearLocalCacheAsync() => Task.Run(() =>
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(AccountsFolder))
            foreach (var dir in Directory.EnumerateDirectories(AccountsFolder))
                foreach (var file in Directory.EnumerateFiles(dir, "cache.db*"))
                    TryDelete(file);
        var media = Path.Combine(App.DataFolder, "cache");
        if (Directory.Exists(media)) TryDeleteDirectory(media);
    });

    public Task OpenLogsFolderAsync()
    {
        Directory.CreateDirectory(LogsFolder);
        Process.Start(new ProcessStartInfo { FileName = LogsFolder, UseShellExecute = true });
        return Task.CompletedTask;
    }

    public async Task RemoveAllLocalDataAsync()
    {
        AppPreferencesStore.RemoveRunEntry();
        // Any credentials left behind (accounts are signed out first).
        foreach (var key in secureStore.Keys(SessionStore.Prefix)) secureStore.Delete(key);
        secureStore.Delete("InterlinedList-active");
        await Log.CloseAndFlushAsync(); // release the log file so it can be deleted
        await Task.Run(() =>
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(App.DataFolder)) TryDeleteDirectory(App.DataFolder);
        });
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes what it can; files still in use are left for the next start.</summary>
    private static void TryDeleteDirectory(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) TryDelete(file);
        foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            try { Directory.Delete(sub); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try { Directory.Delete(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
