using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

public abstract class ScheduledPageBase : ViewModelPage<ScheduledViewModel> { }

/// <summary>Scheduled (spec §6.5): agenda by day or a calendar, publish now, change time, cancel.</summary>
public sealed partial class ScheduledPage : ScheduledPageBase
{
    public ScheduledPage()
    {
        InitializeComponent();
    }

    private static MessageItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as MessageItemViewModel;

    private void OnPublishNowClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ViewModel.PublishNowCommand.Execute(item);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ViewModel.CancelCommand.Execute(item);
    }

    private async void OnRescheduleClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        if (await SchedulePicker.PickAsync("Change time", item.ScheduledAt) is { } when) await ViewModel.RescheduleAsync(item, when);
    }

    private async void OnCalendarDateChanged(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (args.AddedDates.Count > 0) await ViewModel.ShowDayAsync(args.AddedDates[0]);
    }

    private async void OnUpgradeClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.UpgradeUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            await App.Services.GetRequiredService<ILauncher>().OpenAsync(uri);
    }
}
