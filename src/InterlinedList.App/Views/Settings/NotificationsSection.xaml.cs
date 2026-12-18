using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class NotificationsSection : UserControl
{
    public NotificationsSection()
    {
        ViewModel = App.Services.GetRequiredService<NotificationsSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
    }

    public NotificationsSectionViewModel ViewModel { get; }

    // The email column is a string choice per row; set it from code so no converter is needed.
    private void OnEmailLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox box && box.DataContext is NotificationRow row) box.SelectedItem = row.Email;
    }

    private void OnEmailChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: string email } box && box.DataContext is NotificationRow row && row.Email != email)
            row.Email = email;
    }

    private async void OnPauseUntil(object sender, RoutedEventArgs e)
    {
        if (PauseDate.Date is not { } date) return;
        var local = date.Date + PauseTime.Time;
        await ViewModel.PauseUntilAsync(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)));
    }
}
