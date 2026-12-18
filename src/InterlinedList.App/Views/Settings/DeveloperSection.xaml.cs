using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class DeveloperSection : UserControl
{
    private static readonly IReadOnlyList<Choice> GroupChoices = [new("token", "By token"), new("route", "By route")];
    private bool _showingSecret;

    public DeveloperSection()
    {
        ViewModel = App.Services.GetRequiredService<DeveloperSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.BindChoice(UsageGroupRadios, GroupChoices, ViewModel, nameof(DeveloperSectionViewModel.UsageGroupBy),
            () => ViewModel.UsageGroupBy, v => ViewModel.UsageGroupBy = v);
        SettingsUi.Track(this, ViewModel, nameof(DeveloperSectionViewModel.SelectedWebhook), () =>
        {
            WebhookEditor.Visibility = SettingsUi.Show(ViewModel.SelectedWebhook is not null);
            if (!ReferenceEquals(WebhookList.SelectedItem, ViewModel.SelectedWebhook)) WebhookList.SelectedItem = ViewModel.SelectedWebhook;
        });
        SettingsUi.Track(this, ViewModel, nameof(DeveloperSectionViewModel.ShownSecret), () => _ = ShowSecretAsync());
    }

    public DeveloperSectionViewModel ViewModel { get; }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnRevokeToken(object sender, RoutedEventArgs e) => ViewModel.RevokeTokenCommand.Execute(Item<TokenItem>(sender));
    private void OnRedeliver(object sender, RoutedEventArgs e) => ViewModel.RedeliverCommand.Execute(Item<DeliveryItem>(sender));
    private void OnToggleWebhook(object sender, RoutedEventArgs e) => ViewModel.ToggleWebhookPausedCommand.Execute(ViewModel.SelectedWebhook);
    private void OnDeleteWebhook(object sender, RoutedEventArgs e) => ViewModel.DeleteWebhookCommand.Execute(ViewModel.SelectedWebhook);

    private void OnWebhookSelected(object sender, SelectionChangedEventArgs e)
    {
        var selected = WebhookList.SelectedItem as WebhookItem;
        if (!ReferenceEquals(selected, ViewModel.SelectedWebhook)) ViewModel.SelectedWebhook = selected;
    }

    /// <summary>Name, scopes and expiry in a dialog; the token is then shown once.</summary>
    private async void OnCreateToken(object sender, RoutedEventArgs e)
    {
        var name = new TextBox { Header = "Name", MaxLength = 80, Text = ViewModel.NewTokenName, PlaceholderText = "What will use this token?" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(name, "TokenName");
        var scopes = new StackPanel { Spacing = 2 };
        var follow = new List<(OptionItem Item, System.ComponentModel.PropertyChangedEventHandler Handler)>();
        foreach (var scope in ViewModel.Scopes)
        {
            var box = new CheckBox { Content = scope.Value, IsChecked = scope.IsSelected };
            var captured = scope;
            box.Checked += (_, _) => captured.IsSelected = true;
            box.Unchecked += (_, _) => captured.IsSelected = false;
            System.ComponentModel.PropertyChangedEventHandler handler = (_, _) => box.IsChecked = captured.IsSelected; // the preset ticks boxes
            captured.PropertyChanged += handler;
            follow.Add((captured, handler));
            scopes.Children.Add(box);
        }
        var preset = new Button { Content = "For a sync app or CLI" };
        preset.Click += (_, _) =>
        {
            ViewModel.NewTokenName = name.Text;
            ViewModel.ApplySyncPresetCommand.Execute(null);
            name.Text = ViewModel.NewTokenName;
        };
        var expiry = new ComboBox { Header = "Expires after", ItemsSource = DeveloperSectionViewModel.ExpiryChoices.Select(d => $"{d} days").ToList() };
        expiry.SelectedIndex = Math.Max(0, DeveloperSectionViewModel.ExpiryChoices.ToList().IndexOf(ViewModel.NewTokenExpiryDays));
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(name);
        panel.Children.Add(preset);
        panel.Children.Add(new TextBlock { Text = "Scopes", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(new ScrollViewer { Content = scopes, MaxHeight = 260 });
        panel.Children.Add(expiry);
        var dialog = new ContentDialog
        {
            Title = "Create a personal access token",
            Content = panel,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await SettingsUi.ShowAsync(dialog, XamlRoot);
        foreach (var (item, handler) in follow) item.PropertyChanged -= handler;
        if (result != ContentDialogResult.Primary) return;
        ViewModel.NewTokenName = name.Text;
        ViewModel.NewTokenExpiryDays = DeveloperSectionViewModel.ExpiryChoices[Math.Max(0, expiry.SelectedIndex)];
        await ViewModel.CreateTokenCommand.ExecuteAsync(null);
        if (ViewModel.CreatedToken is { } token) await ShowOnceAsync("Your new token", token,
            "Copy this token now. For your security it won't be shown again. Treat it like a password.",
            ViewModel.CopyCreatedTokenCommand.Execute, ViewModel.DismissCreatedTokenCommand.Execute);
    }

    /// <summary>Address and events in a dialog; the signing secret is then shown once.</summary>
    private async void OnCreateWebhook(object sender, RoutedEventArgs e)
    {
        var url = new TextBox { Header = "Address (https://)", Text = ViewModel.NewWebhookUrl, PlaceholderText = "https://example.com/hooks/interlinedlist" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(url, "WebhookUrl");
        var events = new StackPanel { Spacing = 2 };
        foreach (var ev in ViewModel.WebhookEvents)
        {
            var box = new CheckBox { Content = ev.Value, IsChecked = ev.IsSelected };
            var captured = ev;
            box.Checked += (_, _) => captured.IsSelected = true;
            box.Unchecked += (_, _) => captured.IsSelected = false;
            events.Children.Add(box);
        }
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(url);
        panel.Children.Add(new TextBlock { Text = "Events", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(new ScrollViewer { Content = events, MaxHeight = 300 });
        var dialog = new ContentDialog
        {
            Title = "Add a webhook",
            Content = panel,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await SettingsUi.ShowAsync(dialog, XamlRoot) != ContentDialogResult.Primary) return;
        ViewModel.NewWebhookUrl = url.Text;
        await ViewModel.CreateWebhookCommand.ExecuteAsync(null);
    }

    private async Task ShowSecretAsync()
    {
        if (_showingSecret || ViewModel.ShownSecret is not { } secret) return;
        _showingSecret = true;
        try
        {
            await ShowOnceAsync("Signing secret", secret,
                "Use this secret to check the signature on each delivery. Copy it now — it won't be shown again.",
                ViewModel.CopySecretCommand.Execute, ViewModel.DismissSecretCommand.Execute);
        }
        finally
        {
            _showingSecret = false;
        }
    }

    private async Task ShowOnceAsync(string title, string value, string warning, Action<object?> copy, Action<object?> dismiss)
    {
        var box = new TextBox { Text = value, IsReadOnly = true, FontFamily = new FontFamily("Consolas") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "ShownOnceValue");
        var copyButton = new Button { Content = "Copy" };
        copyButton.Click += (_, _) => copy(null);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = warning });
        panel.Children.Add(box);
        panel.Children.Add(copyButton);
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = "Done", DefaultButton = ContentDialogButton.Primary };
        await SettingsUi.ShowAsync(dialog, XamlRoot);
        dismiss(null);
    }
}
