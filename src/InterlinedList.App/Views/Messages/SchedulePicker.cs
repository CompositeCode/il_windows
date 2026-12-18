using InterlinedList.App.Services;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

/// <summary>A small date-and-time dialog for scheduling a draft or changing a scheduled time.</summary>
public static class SchedulePicker
{
    public static async Task<DateTimeOffset?> PickAsync(string title, DateTimeOffset? initial = null)
    {
        var start = initial?.ToLocalTime() ?? DateTimeOffset.Now.AddHours(1);
        var date = new CalendarDatePicker { Header = "Date", Date = start.Date, MinDate = DateTimeOffset.Now.Date };
        var time = new TimePicker { Header = "Time", Time = new TimeSpan(start.Hour, start.Minute, 0) };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(date);
        panel.Children.Add(time);
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "Schedule",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (App.Services.GetRequiredService<IDialogService>() is not DialogService dialogs) return null;
        if (await dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || date.Date is not { } day) return null;
        var local = day.Date + time.Time;
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
}
