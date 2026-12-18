using System.ComponentModel;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public abstract class SettingsPageBase : ViewModelPage<SettingsViewModel> { }

/// <summary>Settings: a section list on the left and the chosen section on the right (spec §10).</summary>
public sealed partial class SettingsPage : SettingsPageBase
{
    private readonly Dictionary<string, UIElement> _sections = new();
    private bool _syncing;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var section in ViewModel.Sections)
        {
            var item = new NavigationViewItem
            {
                Content = section.Label,
                Icon = new FontIcon { Glyph = section.Glyph },
                Tag = section.Key,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, "Settings_" + section.Key);
            SectionNav.MenuItems.Add(item);
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ShowSection(ViewModel.SelectedSection);
    }

    // The view models are app-wide singletons: subscribe only while the page is shown.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelChanged;
        ShowSection(ViewModel.SelectedSection);
        if (App.Current?.Window is { } window) window.Activated += OnWindowActivated;
        var session = App.Services.GetRequiredService<AppSession>();
        session.PropertyChanged += OnSessionChanged;
        SettingsAppServices.ApplyTheme(session.Settings?.Global.Theme);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        if (App.Current?.Window is { } window) window.Activated -= OnWindowActivated;
        App.Services.GetRequiredService<AppSession>().PropertyChanged -= OnSessionChanged;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSession.Settings) && sender is AppSession session)
            SettingsAppServices.ApplyTheme(session.Settings?.Global.Theme);
    }

    /// <summary>Back from the browser (Upgrade, billing, account linking): re-read what may have changed.</summary>
    private async void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        await ViewModel.RefreshOnActivateAsync();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.SelectedSection)) ShowSection(ViewModel.SelectedSection);
    }

    private void OnSectionSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncing || args.SelectedItemContainer?.Tag is not string key) return;
        ViewModel.SelectSectionCommand.Execute(key);
    }

    private void ShowSection(SettingsSection section)
    {
        _syncing = true;
        SectionNav.SelectedItem = SectionNav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == section.Key);
        _syncing = false;
        if (!_sections.TryGetValue(section.Key, out var view))
        {
            view = section.Key switch
            {
                "profile" => new ProfileSection(),
                "account" => new AccountSection(),
                "subscription" => new SubscriptionSection(),
                "preferences" => new PreferencesSection(),
                "notifications" => new NotificationsSection(),
                "privacy" => new PrivacySection(),
                "integrations" => new IntegrationsSection(),
                "developer" => new DeveloperSection(),
                "data" => new DataSection(),
                _ => new AppSection(),
            };
            _sections[section.Key] = view;
        }
        SectionHost.Content = view;
    }
}
