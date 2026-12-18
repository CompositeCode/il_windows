using InterlinedList.Presentation.AccountSettings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.SettingsSections;

public sealed partial class PrivacySection : UserControl
{
    public PrivacySection()
    {
        ViewModel = App.Services.GetRequiredService<PrivacySectionViewModel>();
        InitializeComponent();
        SettingsUi.TrackBindings(this, () => Bindings.Update(), () => Bindings.StopTracking());
        SettingsUi.BindChoice(DmPolicyRadios, PrivacySectionViewModel.DmPolicyChoices, ViewModel,
            nameof(PrivacySectionViewModel.DmPolicy), () => ViewModel.DmPolicy, v => ViewModel.DmPolicy = v);
        SettingsUi.BindChoice(MentionPolicyRadios, PrivacySectionViewModel.MentionPolicyChoices, ViewModel,
            nameof(PrivacySectionViewModel.MentionPolicy), () => ViewModel.MentionPolicy, v => ViewModel.MentionPolicy = v);
        SettingsUi.BindChoice(DurationCombo, PrivacySectionViewModel.DurationChoices, ViewModel,
            nameof(PrivacySectionViewModel.NewMutedWordDuration), () => ViewModel.NewMutedWordDuration, v => ViewModel.NewMutedWordDuration = v);
    }

    public PrivacySectionViewModel ViewModel { get; }

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnApprove(object sender, RoutedEventArgs e) => ViewModel.ApproveRequestCommand.Execute(Item<PersonItem>(sender));
    private void OnReject(object sender, RoutedEventArgs e) => ViewModel.RejectRequestCommand.Execute(Item<PersonItem>(sender));
    private void OnUnblock(object sender, RoutedEventArgs e) => ViewModel.UnblockCommand.Execute(Item<PersonItem>(sender));
    private void OnUnmute(object sender, RoutedEventArgs e) => ViewModel.UnmuteCommand.Execute(Item<PersonItem>(sender));
    private void OnRemoveMutedWord(object sender, RoutedEventArgs e) => ViewModel.RemoveMutedWordCommand.Execute(Item<MutedWordItem>(sender));

    private void OnMuteDurationLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox box && box.ItemsSource is null)
        {
            box.ItemsSource = PrivacySectionViewModel.DurationChoices;
            box.DisplayMemberPath = nameof(Choice.Label);
        }
    }

    private async void OnMuteDurationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: Choice choice } box && box.DataContext is PersonItem person)
        {
            await ViewModel.SetMuteDurationAsync(person, choice.Value);
            box.SelectedItem = null;
        }
    }
}
