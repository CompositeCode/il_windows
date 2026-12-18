using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>A labelled choice for RadioButtons and ComboBoxes.</summary>
public sealed record Choice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A connected account offered as a default cross-posting target.</summary>
public sealed partial class SyndicationTargetOption(string id, string label) : ObservableObject
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// Settings → Preferences (spec §10.4): <c>GET/PATCH /v1/me/settings</c>. Each change is saved on
/// commit, debounced, sending only the keys that changed, so keys this app doesn't know are left
/// as they are on the server. <c>theme</c>, <c>locale</c> and <c>timezone</c> are SubstratalApps
/// account settings shared by every SubstratalApps app; the API refuses them here (422
/// <c>platform_owned</c>, D-77), so they're shown with a link to change them on the web.
/// </summary>
public sealed partial class PreferencesSectionViewModel : SettingsSectionViewModel
{
    public const string GlobalNote =
        "Theme, language and time zone are shared with all SubstratalApps apps: changing them changes them everywhere you use your SubstratalApps account.";

    public static readonly IReadOnlyList<Choice> ThemeChoices = [new("system", "Use Windows setting"), new("light", "Light"), new("dark", "Dark")];
    public static readonly IReadOnlyList<Choice> VisibilityChoices = [new("public", "Public"), new("followers", "Followers only"), new("private", "Only me")];
    public static readonly IReadOnlyList<Choice> TimelineChoices =
        [new("following", "Following"), new("everything", "Everything"), new("mine", "Mine"), new("followers", "Followers")];
    public static readonly IReadOnlyList<Choice> ReducedMotionChoices =
        [new("system", "Follow Windows animation effects"), new("on", "On"), new("off", "Off")];

    private readonly AppSession _session;
    private readonly AccountClient _account;
    private readonly IntegrationsClient _integrations;
    private readonly ILauncher _launcher;
    private readonly Debouncer _save;
    private readonly Dictionary<string, object?> _pending = new();
    private readonly object _gate = new();
    private bool _applying;

    public PreferencesSectionViewModel(AppSession session, AccountClient account, IntegrationsClient integrations, ILauncher launcher,
        INavigationService navigation) : base(navigation)
    {
        _session = session;
        _account = account;
        _integrations = integrations;
        _launcher = launcher;
        _save = new Debouncer(SaveAsync, TimeSpan.FromMilliseconds(600));
    }

    /// <summary>How long input must settle before saving.</summary>
    public TimeSpan SaveDelay { get => _save.Delay; set => _save.Delay = value; }

    public ObservableCollection<SyndicationTargetOption> SyndicationTargets { get; } = new();

    /// <summary>Keys the server returned that this app doesn't show; they're never sent, so they stay as they are.</summary>
    public ObservableCollection<string> OtherKeys { get; } = new();

    // Global (SubstratalApps) keys, read-only here.
    [ObservableProperty] private string _theme = "system";
    [ObservableProperty] private string? _locale;
    [ObservableProperty] private string _timezone = "";

    // Per-app keys.
    [ObservableProperty] private string _defaultVisibility = "public";
    [ObservableProperty] private double _messagesPerPage = 20;
    [ObservableProperty] private double _messageSoftLimit = 666;
    [ObservableProperty] private string _defaultTimelineTab = "following";
    [ObservableProperty] private bool _rememberTimelineTab;
    [ObservableProperty] private bool _showRepliesInTimeline;
    [ObservableProperty] private bool _linkPreviews = true;
    [ObservableProperty] private bool _autoplay = true;
    [ObservableProperty] private string _reducedMotion = "system";

    public string GlobalNoteText => GlobalNote;

    public string ThemeLabel => ThemeChoices.FirstOrDefault(c => c.Value == Theme)?.Label ?? Theme;

    public string LocaleLabel => string.IsNullOrEmpty(Locale) ? "Not set" : DisplayLocale(Locale);

    /// <summary>The time zone, or this PC's when the account has none (<see cref="TimeZoneInfo"/>).</summary>
    public string TimezoneLabel => string.IsNullOrEmpty(Timezone)
        ? (TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : TimeZoneInfo.Local.Id) + " (this PC)"
        : Timezone;

    partial void OnThemeChanged(string value) => OnPropertyChanged(nameof(ThemeLabel));
    partial void OnLocaleChanged(string? value) => OnPropertyChanged(nameof(LocaleLabel));
    partial void OnTimezoneChanged(string value) => OnPropertyChanged(nameof(TimezoneLabel));

    private static string DisplayLocale(string tag)
    {
        try { return new System.Globalization.CultureInfo(tag).DisplayName; }
        catch (System.Globalization.CultureNotFoundException) { return tag; }
    }

    protected override async Task LoadCoreAsync()
    {
        var settings = await _account.GetSettingsAsync();
        _session.Settings = settings;
        Apply(settings);
        try
        {
            var accounts = await _integrations.ListAsync();
            var selected = settings.Resolved.DefaultSyndicationTargets ?? [];
            SyndicationTargets.Clear();
            foreach (var a in accounts)
            {
                var option = new SyndicationTargetOption(a.Id, $"{a.Display ?? a.Handle ?? a.Platform} ({PlatformName(a.Platform)})")
                {
                    IsSelected = selected.Contains(a.Id),
                };
                option.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SyndicationTargetOption.IsSelected))
                        Queue("default_syndication_targets", SyndicationTargets.Where(t => t.IsSelected).Select(t => t.Id).ToList());
                };
                SyndicationTargets.Add(option);
            }
        }
        catch (ApiException)
        {
            // Cross-posting targets are optional here; the rest of the page still works.
        }
    }

    public static string PlatformName(string platform) => platform switch
    {
        "x" => "X",
        "github" => "GitHub",
        "linkedin" => "LinkedIn",
        "bluesky" => "Bluesky",
        "mastodon" => "Mastodon",
        _ => platform,
    };

    private void Apply(Settings s)
    {
        _applying = true;
        try
        {
            var r = s.Resolved;
            Theme = s.Global.Theme ?? "system";
            Locale = s.Global.Locale;
            Timezone = s.Global.Timezone;
            DefaultVisibility = r.DefaultVisibility ?? "public";
            MessagesPerPage = r.MessagesPerPage ?? 20;
            MessageSoftLimit = r.MessageSoftLimit ?? s.Projected.MessageSoftLimit ?? 666;
            DefaultTimelineTab = r.DefaultTimelineTab ?? "following";
            RememberTimelineTab = r.RememberTimelineTab ?? false;
            ShowRepliesInTimeline = r.ShowRepliesInTimeline ?? s.Projected.ShowRepliesInTimeline;
            LinkPreviews = r.LinkPreviews ?? true;
            Autoplay = r.Autoplay ?? true;
            ReducedMotion = r.ReducedMotion ?? "system";
            OtherKeys.Clear();
            foreach (var key in (r.ExtensionData?.Keys ?? Enumerable.Empty<string>()).OrderBy(k => k)) OtherKeys.Add(key);
        }
        finally
        {
            _applying = false;
        }
    }

    partial void OnDefaultVisibilityChanged(string value) => Queue("default_visibility", value);
    partial void OnDefaultTimelineTabChanged(string value) => Queue("default_timeline_tab", value);
    partial void OnRememberTimelineTabChanged(bool value) => Queue("remember_timeline_tab", value);
    partial void OnShowRepliesInTimelineChanged(bool value) => Queue("show_replies_in_timeline", value);
    partial void OnLinkPreviewsChanged(bool value) => Queue("link_previews", value);
    partial void OnAutoplayChanged(bool value) => Queue("autoplay", value);
    partial void OnReducedMotionChanged(string value) => Queue("reduced_motion", value);

    partial void OnMessagesPerPageChanged(double value)
    {
        if (_applying) return;
        if (double.IsNaN(value) || value < 10 || value > 100)
        {
            ErrorMessage = "Messages per page can be 10 to 100.";
            return;
        }
        Queue("messages_per_page", (long)Math.Round(value));
    }

    partial void OnMessageSoftLimitChanged(double value)
    {
        if (_applying) return;
        var limits = _session.Limits?.Limits.MessageLength;
        var min = limits?.SoftMin is > 0 ? limits.SoftMin : 100;
        var max = limits?.HardMax is > 0 ? limits.HardMax : 5000;
        if (double.IsNaN(value) || value < min || value > max)
        {
            ErrorMessage = $"Max message length can be {min:N0} to {max:N0} characters.";
            return;
        }
        Queue("message_soft_limit", (long)Math.Round(value));
    }

    private void Queue(string key, object? value)
    {
        if (_applying) return;
        lock (_gate) _pending[key] = value;
        SavedText = null;
        _save.Trigger();
    }

    /// <summary>Saves any pending change now (also used when leaving the page).</summary>
    public Task FlushAsync() => _save.FlushAsync();

    public override void OnNavigatedFrom() => _ = FlushAsync();

    private async Task SaveAsync()
    {
        Dictionary<string, object?> changes;
        lock (_gate)
        {
            if (_pending.Count == 0) return;
            changes = new Dictionary<string, object?>(_pending);
            _pending.Clear();
        }
        var ok = await SectionRunAsync(async () =>
        {
            var settings = await _account.PatchSettingsAsync(changes);
            _session.Settings = settings;
        }, showBusy: false);
        if (ok) MarkSaved();
        else if (_session.Settings is { } current) Apply(current);
    }

    [RelayCommand]
    private Task ChangeGlobalSettingsOnWebAsync() => _launcher.OpenAsync(SettingsLinks.Preferences);
}
