using CommunityToolkit.Mvvm.ComponentModel;

namespace InterlinedList.Presentation.Services;

/// <summary>Counts shown on navigation items. Feature view models update them.</summary>
public sealed partial class Badges : ObservableObject
{
    [ObservableProperty] private int _unreadNotifications;
    [ObservableProperty] private int _newTimelineMessages;
    [ObservableProperty] private int _drafts;
    [ObservableProperty] private int _scheduled;
    [ObservableProperty] private int _followRequests;
}
