using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class IntegrationsSection : UserControl
{
    public IntegrationsSection()
    {
        ViewModel = App.Services.GetRequiredService<IntegrationsSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
    }

    public IntegrationsSectionViewModel ViewModel { get; }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    /// <summary>The account a row's button or menu item belongs to (flyout items carry its id in Tag).</summary>
    private IntegrationItem? Account(object sender) =>
        (sender as FrameworkElement)?.Tag is string id ? ViewModel.Accounts.FirstOrDefault(a => a.Id == id) : Item<IntegrationItem>(sender);

    private void OnVerify(object sender, RoutedEventArgs e) => ViewModel.VerifyCommand.Execute(Account(sender));
    private void OnReconnect(object sender, RoutedEventArgs e) => ViewModel.ReconnectCommand.Execute(Account(sender));
    private void OnMakeDefault(object sender, RoutedEventArgs e) => ViewModel.MakeDefaultCommand.Execute(Account(sender));
    private void OnRename(object sender, RoutedEventArgs e) => ViewModel.RenameCommand.Execute(Account(sender));
    private void OnDisconnect(object sender, RoutedEventArgs e) => ViewModel.DisconnectCommand.Execute(Account(sender));

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        if (Item<LinkProviderItem>(sender) is { } provider) ViewModel.ConnectCommand.Execute(provider.Provider);
    }
}
