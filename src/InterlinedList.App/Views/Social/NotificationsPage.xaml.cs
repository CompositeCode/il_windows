using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Social;

public abstract class NotificationsPageBase : ViewModelPage<NotificationsViewModel> { }

/// <summary>The notifications inbox (spec §13): filters, mark read/unread/archive, Mark all read; clicking opens the route.</summary>
public sealed partial class NotificationsPage : NotificationsPageBase
{
    private bool _syncing;

    public NotificationsPage()
    {
        InitializeComponent();
        _syncing = true;
        StateBox.SelectedItem = ViewModel.StateOptions.FirstOrDefault(o => o.Value == ViewModel.StateFilter);
        CategoryBox.SelectedItem = ViewModel.CategoryOptions.FirstOrDefault(o => o.Value == ViewModel.CategoryFilter);
        _syncing = false;
    }

    private void OnStateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && StateBox.SelectedItem is FilterOption o) ViewModel.StateFilter = o.Value;
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && CategoryBox.SelectedItem is FilterOption o) ViewModel.CategoryFilter = o.Value;
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NotificationItem item) ViewModel.OpenCommand.Execute(item);
    }

    private void OnMarkReadClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<NotificationItem>(sender) is { } item) ViewModel.MarkReadCommand.Execute(item);
    }

    private void OnMarkUnreadClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<NotificationItem>(sender) is { } item) ViewModel.MarkUnreadCommand.Execute(item);
    }

    private void OnArchiveClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<NotificationItem>(sender) is { } item) ViewModel.ArchiveCommand.Execute(item);
    }
}
