using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>A Settings section in the left list.</summary>
public sealed record SettingsSection(string Key, string Label, string Glyph, SettingsSectionViewModel ViewModel);

/// <summary>
/// The Settings page (spec §10): a section list mirroring the web plus the client-only App
/// section. The navigation parameter is a section key ("account", "notifications", …), also
/// reached from <c>/settings/{section}</c> links.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    public SettingsViewModel(ProfileSectionViewModel profile, AccountSectionViewModel account, SubscriptionSectionViewModel subscription,
        PreferencesSectionViewModel preferences, NotificationsSectionViewModel notifications, PrivacySectionViewModel privacy,
        IntegrationsSectionViewModel integrations, DeveloperSectionViewModel developer, DataSectionViewModel data, AppSectionViewModel app,
        Services.AppSession session)
    {
        Profile = profile;
        Account = account;
        Subscription = subscription;
        Preferences = preferences;
        Notifications = notifications;
        Privacy = privacy;
        Integrations = integrations;
        Developer = developer;
        Data = data;
        App = app;
        Sections =
        [
            new("profile", "Profile", "", profile),
            new("account", "Account", "", account),
            new("subscription", "Subscription", "", subscription),
            new("preferences", "Preferences", "", preferences),
            new("notifications", "Notifications", "", notifications),
            new("privacy", "Privacy & Safety", "", privacy),
            new("integrations", "Integrations", "", integrations),
            new("developer", "Developer", "", developer),
            new("data", "Data", "", data),
            new("app", "App", "", app),
        ];
        _selectedSection = Sections[0];

        // Sections are shared; a different account means everything must be read again.
        _accountId = session.Me?.Id;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Services.AppSession.Me) || session.Me is not { } me || me.Id == _accountId) return;
            _accountId = me.Id;
            foreach (var s in Sections) s.ViewModel.IsLoaded = false;
        };
    }

    private string? _accountId;

    public ProfileSectionViewModel Profile { get; }
    public AccountSectionViewModel Account { get; }
    public SubscriptionSectionViewModel Subscription { get; }
    public PreferencesSectionViewModel Preferences { get; }
    public NotificationsSectionViewModel Notifications { get; }
    public PrivacySectionViewModel Privacy { get; }
    public IntegrationsSectionViewModel Integrations { get; }
    public DeveloperSectionViewModel Developer { get; }
    public DataSectionViewModel Data { get; }
    public AppSectionViewModel App { get; }

    public IReadOnlyList<SettingsSection> Sections { get; }

    [ObservableProperty] private SettingsSection _selectedSection;

    partial void OnSelectedSectionChanged(SettingsSection? oldValue, SettingsSection newValue)
    {
        oldValue?.ViewModel.OnNavigatedFrom();
        _ = newValue.ViewModel.LoadAsync();
    }

    /// <summary>Maps a section key or alias (web paths, links) to a section.</summary>
    public SettingsSection? Find(string? key)
    {
        var k = (key ?? "").Trim().Trim('/').ToLowerInvariant();
        if (k.StartsWith("settings/", StringComparison.Ordinal)) k = k["settings/".Length..];
        k = k switch
        {
            "" => "profile",
            "privacy-safety" or "privacy-and-safety" or "safety" or "blocks" or "mutes" or "follow-requests" => "privacy",
            "billing" or "plan" or "upgrade" => "subscription",
            "developers" or "tokens" or "api" or "webhooks" => "developer",
            "export" or "exports" or "import" or "imports" => "data",
            "security" or "sessions" or "two-factor" or "email" or "password" => "account",
            "connections" or "connected-accounts" => "integrations",
            "appearance" or "display" => "preferences",
            _ => k,
        };
        return Sections.FirstOrDefault(s => s.Key == k);
    }

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        var section = Find(parameter as string) ?? SelectedSection;
        if (section != SelectedSection) SelectedSection = section; // loads it
        else await section.ViewModel.LoadAsync();
    }

    public override void OnNavigatedFrom() => SelectedSection.ViewModel.OnNavigatedFrom();

    [RelayCommand]
    private void SelectSection(string key)
    {
        if (Find(key) is { } section) SelectedSection = section;
    }

    /// <summary>Call when the app window is activated again (after Upgrade, billing or linking in the browser).</summary>
    public async Task RefreshOnActivateAsync()
    {
        await Subscription.RefreshOnActivateAsync();
        await Integrations.RefreshOnActivateAsync();
    }
}
