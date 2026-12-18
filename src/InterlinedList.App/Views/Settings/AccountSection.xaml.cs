using InterlinedList.Api.Auth;
using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class AccountSection : UserControl
{
    private bool _dialogOpen;

    public AccountSection()
    {
        ViewModel = App.Services.GetRequiredService<AccountSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.Track(this, ViewModel, nameof(AccountSectionViewModel.TwoFactorStep), () => _ = ShowTwoFactorStepAsync());
    }

    public AccountSectionViewModel ViewModel { get; }

    private void OnRevokeSession(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SessionItem s) ViewModel.RevokeSessionCommand.Execute(s);
    }

    private void OnSwitchAccount(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AccountSession a) ViewModel.SwitchAccountCommand.Execute(a);
    }

    /// <summary>Two-factor setup runs in dialogs: scan + confirm, then the recovery codes once.</summary>
    private async Task ShowTwoFactorStepAsync()
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            while (ViewModel.TwoFactorStep == TwoFactorStep.Scan)
            {
                if (!await ShowScanDialogAsync())
                {
                    ViewModel.CancelTwoFactorSetupCommand.Execute(null);
                    return;
                }
                await ViewModel.ConfirmTwoFactorCommand.ExecuteAsync(null);
            }
            if (ViewModel.TwoFactorStep == TwoFactorStep.RecoveryCodes) await ShowRecoveryCodesDialogAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<bool> ShowScanDialogAsync()
    {
        var qr = new Image { Width = 200, Height = 200, Source = await SettingsUi.QrCodeAsync(ViewModel.OtpauthUri) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(qr, "QR code for your authenticator app");
        var code = new TextBox { Header = "Code from the app", PlaceholderText = "123456", InputScope = NumberScope(), Text = ViewModel.TotpCode };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(code, "TotpCode");
        var key = new TextBlock { Text = ViewModel.ManualKey, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Consolas"), FontSize = 16 };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Scan this code with your authenticator app, or type the key, then enter the 6-digit code it shows.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(qr);
        panel.Children.Add(key);
        if (ViewModel.ErrorMessage is { } error) panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = error });
        panel.Children.Add(code);
        var dialog = new ContentDialog
        {
            Title = "Set up two-factor authentication",
            Content = panel,
            PrimaryButtonText = "Confirm",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await SettingsUi.ShowAsync(dialog, XamlRoot);
        ViewModel.TotpCode = code.Text;
        return result == ContentDialogResult.Primary;
    }

    private async Task ShowRecoveryCodesDialogAsync()
    {
        var list = new TextBlock
        {
            Text = string.Join(Environment.NewLine, ViewModel.RecoveryCodes),
            FontFamily = new FontFamily("Consolas"),
            IsTextSelectionEnabled = true,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(list, "RecoveryCodes");
        var copy = new Button { Content = "Copy" };
        copy.Click += (_, _) => ViewModel.CopyRecoveryCodesCommand.Execute(null);
        var save = new Button { Content = "Save as file" };
        save.Click += async (_, _) => await ViewModel.SaveRecoveryCodesCommand.ExecuteAsync(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(copy);
        buttons.Children.Add(save);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "Keep these 10 recovery codes somewhere safe. Each works once if you lose your authenticator app. They won't be shown again.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        var dialog = new ContentDialog
        {
            Title = "Your recovery codes",
            Content = panel,
            PrimaryButtonText = "I've saved them",
            DefaultButton = ContentDialogButton.Primary,
        };
        await SettingsUi.ShowAsync(dialog, XamlRoot);
        ViewModel.DoneWithRecoveryCodesCommand.Execute(null);
    }

    private static Microsoft.UI.Xaml.Input.InputScope NumberScope()
    {
        var scope = new Microsoft.UI.Xaml.Input.InputScope();
        scope.Names.Add(new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number));
        return scope;
    }
}
