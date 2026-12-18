namespace InterlinedList.Presentation.AccountSettings;

/// <summary>
/// Client-only preferences kept on this PC (spec §10.5): not account settings, so they're
/// stored locally. The WinUI app keeps them in <c>%LOCALAPPDATA%\InterlinedList\app-preferences.json</c>
/// and writes the HKCU Run key for "Start with Windows".
/// </summary>
public interface IAppPreferences
{
    /// <summary>Keep running in the notification area when the window is closed. Default off.</summary>
    bool KeepRunningInNotificationArea { get; set; }

    /// <summary>Start with Windows (HKCU Run key). Default off.</summary>
    bool StartWithWindows { get; set; }

    event EventHandler? Changed;
}

/// <summary>Platform actions for Settings → App (spec §10.10, §15.3).</summary>
public interface IAppMaintenance
{
    /// <summary>App version shown in About, for example <c>0.1.0</c>.</summary>
    string Version { get; }

    /// <summary>Where logs are written.</summary>
    string LogsFolder { get; }

    /// <summary>Deletes cached data (per-account caches, downloaded media); sessions stay signed in.</summary>
    Task ClearLocalCacheAsync();

    /// <summary>Opens the logs folder in File Explorer.</summary>
    Task OpenLogsFolderAsync();

    /// <summary>
    /// Removes everything the app keeps for this Windows user: caches, logs, local preferences,
    /// the Start-with-Windows entry and any stored credentials. Run after every account is signed out.
    /// </summary>
    Task RemoveAllLocalDataAsync();
}

/// <summary>In-memory preferences for hosts without local storage (tests, previews).</summary>
public sealed class InMemoryAppPreferences : IAppPreferences
{
    private bool _keepRunning;
    private bool _startWithWindows;

    public bool KeepRunningInNotificationArea
    {
        get => _keepRunning;
        set { if (_keepRunning == value) return; _keepRunning = value; Changed?.Invoke(this, EventArgs.Empty); }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set { if (_startWithWindows == value) return; _startWithWindows = value; Changed?.Invoke(this, EventArgs.Empty); }
    }

    public event EventHandler? Changed;
}

/// <summary>Maintenance for hosts without a Windows shell (tests): records what was asked.</summary>
public sealed class HeadlessAppMaintenance : IAppMaintenance
{
    public string Version { get; init; } = typeof(HeadlessAppMaintenance).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    public string LogsFolder { get; init; } = Path.Combine(Path.GetTempPath(), "InterlinedList", "logs");
    public int CacheClears { get; private set; }
    public int LogsOpened { get; private set; }
    public int LocalDataRemovals { get; private set; }

    public Task ClearLocalCacheAsync() { CacheClears++; return Task.CompletedTask; }
    public Task OpenLogsFolderAsync() { LogsOpened++; return Task.CompletedTask; }
    public Task RemoveAllLocalDataAsync() { LocalDataRemovals++; return Task.CompletedTask; }
}

/// <summary>Web pages Settings links to.</summary>
public static class SettingsLinks
{
    /// <summary>The website's account page, for anything the app can't do itself.</summary>
    public static readonly Uri DeleteAccount = new("https://interlinedlist.com/settings/account");

    /// <summary>Display name, language, time zone and theme belong to the SubstratalApps account (D-77).</summary>
    public static readonly Uri PlatformAccount = new("https://interlinedlist.com/settings/account");

    public static readonly Uri Preferences = new("https://interlinedlist.com/settings/preferences");

    /// <summary>Where the billing portal returns to.</summary>
    public const string BillingReturn = "https://interlinedlist.com/settings/subscription";

    public static readonly Uri ApiReference = new("https://interlinedlist.com/developers");

    public static readonly Uri Help = new("https://interlinedlist.com/help");
}
