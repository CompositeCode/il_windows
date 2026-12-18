using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>One category row of the notification grid.</summary>
public sealed partial class NotificationRow : ObservableObject
{
    public NotificationRow(string key, string label, string group, bool alwaysInApp)
    {
        Key = key;
        Label = label;
        Group = group;
        AlwaysInApp = alwaysInApp;
    }

    public string Key { get; }
    public string Label { get; }
    public string Group { get; }

    /// <summary><c>account.standing</c> is always delivered in-app.</summary>
    public bool AlwaysInApp { get; }

    public bool CanChangeInApp => !AlwaysInApp;

    public IReadOnlyList<string> EmailChoices => NotificationCategories.EmailChoices;

    [ObservableProperty] private bool _inApp;
    [ObservableProperty] private bool _push;
    [ObservableProperty] private string _email = "off";

    public AppSettingsNotificationMatrixValue ToValue() => new() { InApp = InApp || AlwaysInApp, Push = Push, Email = Email };
}

/// <summary>
/// Settings → Notifications (spec §10.5): the category × channel grid (<c>PUT</c> always sends
/// every row), pause, quiet hours, digest time, and the client-only tray / start-up options.
/// </summary>
public sealed partial class NotificationsSectionViewModel : SettingsSectionViewModel
{
    public static readonly IReadOnlyList<Choice> PauseChoices =
        [new("1", "1 hour"), new("8", "8 hours"), new("24", "24 hours")];

    private readonly AppSession _session;
    private readonly AccountClient _account;
    private readonly SettingsClient _settings;
    private readonly NotificationMatrixStore _store;
    private readonly IAppPreferences _preferences;
    private readonly IDialogService _dialogs;
    private readonly Debouncer _saveMatrix;
    private bool _applying;

    public NotificationsSectionViewModel(AppSession session, AccountClient account, SettingsClient settings, NotificationMatrixStore store,
        IAppPreferences preferences, IDialogService dialogs, INavigationService navigation) : base(navigation)
    {
        _session = session;
        _account = account;
        _settings = settings;
        _store = store;
        _preferences = preferences;
        _dialogs = dialogs;
        _saveMatrix = new Debouncer(SaveMatrixAsync, TimeSpan.FromMilliseconds(600));
        _keepRunningInNotificationArea = preferences.KeepRunningInNotificationArea;
        _startWithWindows = preferences.StartWithWindows;
    }

    public TimeSpan SaveDelay { get => _saveMatrix.Delay; set => _saveMatrix.Delay = value; }

    public ObservableCollection<NotificationRow> Rows { get; } = new();

    public static IReadOnlyList<int> DigestHours { get; } = Enumerable.Range(0, 24).ToList();

    [ObservableProperty] private DateTimeOffset? _pushPausedUntil;
    [ObservableProperty] private bool _quietHoursEnabled;
    [ObservableProperty] private TimeSpan _quietStart = new(22, 0, 0);
    [ObservableProperty] private TimeSpan _quietEnd = new(7, 0, 0);
    [ObservableProperty] private double _digestHour = 8;
    [ObservableProperty] private bool _keepRunningInNotificationArea;
    [ObservableProperty] private bool _startWithWindows;

    public bool IsPaused => PushPausedUntil is { } until && until > DateTimeOffset.UtcNow;

    public string PauseText => PushPausedUntil is { } until && until > DateTimeOffset.UtcNow
        ? $"Push notifications are paused until {until.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}."
        : "Push notifications are on.";

    /// <summary>Windows has no server push yet (gaps.md G14): "push" here means toasts while the app runs.</summary>
    public const string PushNote =
        "On this PC, push notifications appear as Windows notifications while InterlinedList (or its notification-area icon) is running. " +
        "Pause and quiet hours apply to them too.";

    public string PushNoteText => PushNote;

    partial void OnPushPausedUntilChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PauseText));
    }

    protected override async Task LoadCoreAsync()
    {
        var matrixTask = _settings.GetNotificationPreferencesAsync();
        var settingsTask = _account.GetSettingsAsync();
        await Task.WhenAll(matrixTask, settingsTask);
        _session.Settings = settingsTask.Result;
        ApplyMatrix(matrixTask.Result);
        ApplySettings(settingsTask.Result);
    }

    private void ApplyMatrix(IReadOnlyDictionary<string, AppSettingsNotificationMatrixValue> matrix)
    {
        _store.Set(_session.Account?.AccountId, matrix);
        _applying = true;
        try
        {
            Rows.Clear();
            foreach (var c in NotificationCategories.All)
                Rows.Add(MakeRow(c.Key, c.Label, c.Group, c.AlwaysInApp, matrix.GetValueOrDefault(c.Key) ?? c.Defaults));
            // Categories the server added after this app was built: show them by key and keep them.
            foreach (var (key, value) in matrix.Where(kv => NotificationCategories.Find(kv.Key) is null).OrderBy(kv => kv.Key))
                Rows.Add(MakeRow(key, key, "Other", false, value));
        }
        finally
        {
            _applying = false;
        }
    }

    private NotificationRow MakeRow(string key, string label, string group, bool alwaysInApp, AppSettingsNotificationMatrixValue value)
    {
        var row = new NotificationRow(key, label, group, alwaysInApp)
        {
            InApp = value.InApp || alwaysInApp,
            Push = value.Push,
            Email = NotificationCategories.EmailChoices.Contains(value.Email) ? value.Email : "off",
        };
        row.PropertyChanged += (_, _) => OnRowChanged();
        return row;
    }

    private void ApplySettings(Settings settings)
    {
        _applying = true;
        try
        {
            var r = settings.Resolved;
            PushPausedUntil = DateTimeOffset.TryParse(r.PushPausedUntil, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var p)
                ? p : null;
            var quiet = r.NotificationQuietHours;
            QuietHoursEnabled = quiet?.Enabled ?? false;
            QuietStart = LocalToastPolicy.TryParseTime(quiet?.Start, out var s) ? s : new TimeSpan(22, 0, 0);
            QuietEnd = LocalToastPolicy.TryParseTime(quiet?.End, out var e) ? e : new TimeSpan(7, 0, 0);
            DigestHour = r.DigestHour ?? 8;
        }
        finally
        {
            _applying = false;
        }
    }

    private void OnRowChanged()
    {
        if (_applying) return;
        SavedText = null;
        _saveMatrix.Trigger();
    }

    /// <summary>The whole matrix as it will be sent: every row, always.</summary>
    public Dictionary<string, AppSettingsNotificationMatrixValue> CurrentMatrix() =>
        Rows.ToDictionary(r => r.Key, r => r.ToValue());

    public Task FlushAsync() => _saveMatrix.FlushAsync();

    public override void OnNavigatedFrom() => _ = FlushAsync();

    private async Task SaveMatrixAsync()
    {
        var matrix = CurrentMatrix();
        if (matrix.Count == 0) return;
        var ok = await SectionRunAsync(async () =>
        {
            var saved = await _settings.PutNotificationPreferencesAsync(matrix);
            _store.Set(_session.Account?.AccountId, saved);
        }, showBusy: false);
        if (ok) MarkSaved();
    }

    [RelayCommand]
    private async Task ResetToDefaultsAsync()
    {
        if (!await _dialogs.ConfirmAsync("Reset notifications", "Put every notification back to its default?", "Reset")) return;
        _applying = true;
        try
        {
            foreach (var row in Rows)
            {
                var d = NotificationCategories.Find(row.Key)?.Defaults;
                if (d is null) continue; // unknown categories keep their value
                row.InApp = d.InApp || row.AlwaysInApp;
                row.Push = d.Push;
                row.Email = d.Email;
            }
        }
        finally
        {
            _applying = false;
        }
        _saveMatrix.Trigger();
        await _saveMatrix.FlushAsync();
    }

    // ── Pause ──

    [RelayCommand]
    private Task PauseForHoursAsync(string? hours) =>
        double.TryParse(hours, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0
            ? PauseUntilAsync(DateTimeOffset.UtcNow.AddHours(h))
            : Task.CompletedTask;

    /// <summary>Pauses pushes until a chosen moment ("custom").</summary>
    public async Task PauseUntilAsync(DateTimeOffset until)
    {
        if (until <= DateTimeOffset.UtcNow)
        {
            ErrorMessage = "Choose a time in the future.";
            return;
        }
        if (await PatchAsync("push_paused_until", until.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)))
            PushPausedUntil = until;
    }

    [RelayCommand]
    private async Task ResumePushAsync()
    {
        if (await PatchAsync("push_paused_until", null)) PushPausedUntil = null;
    }

    // ── Quiet hours and digest ──

    partial void OnQuietHoursEnabledChanged(bool value) => SaveQuietHours();
    partial void OnQuietStartChanged(TimeSpan value) => SaveQuietHours();
    partial void OnQuietEndChanged(TimeSpan value) => SaveQuietHours();

    private void SaveQuietHours()
    {
        if (_applying) return;
        _ = PatchAsync("notification_quiet_hours", new Dictionary<string, object?>
        {
            ["enabled"] = QuietHoursEnabled,
            ["start"] = Hhmm(QuietStart),
            ["end"] = Hhmm(QuietEnd),
        });
    }

    public static string Hhmm(TimeSpan t) => $"{(int)t.TotalHours % 24:00}:{t.Minutes:00}";

    partial void OnDigestHourChanged(double value)
    {
        if (_applying) return;
        if (double.IsNaN(value) || value < 0 || value > 23)
        {
            ErrorMessage = "Choose an hour from 0 to 23.";
            return;
        }
        _ = PatchAsync("digest_hour", (long)value);
    }

    private Task<bool> _lastPatch = Task.FromResult(true);

    /// <summary>Waits for the last settings write (tests and page exit).</summary>
    public Task WhenSavedAsync() => _lastPatch;

    private Task<bool> PatchAsync(string key, object? value)
    {
        SavedText = null;
        var previous = _lastPatch;
        _lastPatch = Run();
        return _lastPatch;

        async Task<bool> Run()
        {
            await previous;
            var ok = await SectionRunAsync(async () =>
            {
                var settings = await _account.PatchSettingsAsync(new Dictionary<string, object?> { [key] = value });
                _session.Settings = settings;
            }, showBusy: false);
            if (ok) MarkSaved();
            return ok;
        }
    }

    // ── Client-only ──

    partial void OnKeepRunningInNotificationAreaChanged(bool value) => _preferences.KeepRunningInNotificationArea = value;
    partial void OnStartWithWindowsChanged(bool value) => _preferences.StartWithWindows = value;
}
