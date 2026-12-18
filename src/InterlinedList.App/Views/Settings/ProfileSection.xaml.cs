using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class ProfileSection : UserControl
{
    public ProfileSection()
    {
        ViewModel = App.Services.GetRequiredService<ProfileSectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.Track(this, ViewModel, nameof(ProfileSectionViewModel.AvatarUrl),
            () => AvatarPicture.ProfilePicture = SettingsUi.ImageFrom(ViewModel.AvatarUrl));
        SettingsUi.Track(this, ViewModel, nameof(ProfileSectionViewModel.HeaderUrl),
            () => HeaderImage.Source = SettingsUi.ImageFrom(ViewModel.HeaderUrl));
    }

    public ProfileSectionViewModel ViewModel { get; }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnMoveLinkUp(object sender, RoutedEventArgs e) => ViewModel.MoveLinkUpCommand.Execute(Item<ProfileLinkItem>(sender));
    private void OnMoveLinkDown(object sender, RoutedEventArgs e) => ViewModel.MoveLinkDownCommand.Execute(Item<ProfileLinkItem>(sender));
    private void OnRemoveLink(object sender, RoutedEventArgs e) => ViewModel.RemoveLinkCommand.Execute(Item<ProfileLinkItem>(sender));
    private void OnMovePinnedUp(object sender, RoutedEventArgs e) => ViewModel.MovePinnedUpCommand.Execute(Item<PinnedItem>(sender));
    private void OnMovePinnedDown(object sender, RoutedEventArgs e) => ViewModel.MovePinnedDownCommand.Execute(Item<PinnedItem>(sender));
    private void OnRemovePinned(object sender, RoutedEventArgs e) => ViewModel.RemovePinnedCommand.Execute(Item<PinnedItem>(sender));
}
