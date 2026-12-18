using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml;

namespace InterlinedList.App.Views.Messages;

public abstract class DraftsPageBase : ViewModelPage<DraftsViewModel> { }

/// <summary>Drafts (spec §6.5): edit in the composer, publish now or later, delete.</summary>
public sealed partial class DraftsPage : DraftsPageBase
{
    public DraftsPage()
    {
        InitializeComponent();
    }

    private static MessageItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as MessageItemViewModel;

    private void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ViewModel.EditCommand.Execute(item);
    }

    private void OnPublishClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ViewModel.PublishCommand.Execute(item);
    }

    private async void OnScheduleClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        if (await SchedulePicker.PickAsync("Schedule draft") is { } when) await ViewModel.PublishAtAsync(item, when);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ViewModel.DeleteCommand.Execute(item);
    }
}
