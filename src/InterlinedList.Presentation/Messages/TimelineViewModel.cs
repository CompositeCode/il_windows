using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Messages;

public sealed record TimelineTab(string Key, string Label);

/// <summary>
/// Home (spec §6.1): Following / Everything / Mine / Followers, the inline composer, and the
/// "N new messages" pill fed by <c>timeline.new</c> and caught up with
/// <c>GET /v1/timeline/updates</c> after every (re)connect. One instance for the app, so the
/// navigation badge keeps counting while another page is open.
/// </summary>
public sealed partial class TimelineViewModel : MessageListViewModel
{
    private readonly HashSet<string> _newIds = new(StringComparer.Ordinal);
    private int _caughtUp;
    private string? _loadedFor;
    private bool _changingTab;
    private CancellationTokenSource? _pollCts;

    public TimelineViewModel(MessageServices services, ComposerViewModel composer) : base(services)
    {
        Composer = composer;
        Composer.Activate();
        StartListening();
        S.TimelineNew += OnTimelineNew;
        S.Session.CatchUp += OnCatchUp;
        S.Session.PropertyChanged += OnSessionChanged;
    }

    public static IReadOnlyList<TimelineTab> Tabs { get; } =
    [
        new("following", "Following"),
        new("everything", "Everything"),
        new("mine", "Mine"),
        new("followers", "Followers"),
    ];

    /// <summary>The inline composer at the top of Home.</summary>
    public ComposerViewModel Composer { get; }

    [ObservableProperty] private string _selectedTab = "following";
    [ObservableProperty] private int _newMessagesCount;

    public string NewMessagesText => NewMessagesCount == 1 ? "1 new message" : $"{NewMessagesCount} new messages";

    public bool HasNewMessages => NewMessagesCount > 0;

    /// <summary>Polling interval used only while realtime is unavailable (spec §5.4).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(60);

    protected override Task<Page<Message>> FetchAsync(PageRequest page) => S.Timeline.GetAsync(SelectedTab, page);

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        StartPolling();
        var account = S.MyId;
        if (_loadedFor != account || !IsLoaded)
        {
            _changingTab = true;
            SelectedTab = DefaultTab();
            _changingTab = false;
            _loadedFor = account;
            await Task.WhenAll(Composer.InitializeAsync(), RefreshAsync(), S.RefreshBadgesAsync());
        }
        else if (HasNewMessages)
        {
            await ShowNewMessagesAsync();
        }
    }

    public override void OnNavigatedFrom()
    {
        // Keep listening: the Home badge counts new messages while another page is open.
        _pollCts?.Cancel();
    }

    private string DefaultTab()
    {
        var tab = S.Session.Settings?.Resolved.DefaultTimelineTab;
        return Tabs.Any(t => t.Key == tab) ? tab! : "following";
    }

    partial void OnSelectedTabChanged(string value)
    {
        if (_changingTab) return;
        ClearNew();
        _ = RefreshAsync();
        // "Remember the last tab I open" saves the tab as the default.
        if (S.Session.Settings?.Resolved.RememberTimelineTab == true && S.Session.Settings.Resolved.DefaultTimelineTab != value)
            _ = SaveTabAsync(value);
    }

    private async Task SaveTabAsync(string tab)
    {
        try
        {
            S.Session.Settings = await S.Account.PatchSettingsAsync(new Dictionary<string, object?> { ["default_timeline_tab"] = tab });
        }
        catch (ApiException)
        {
            // Not worth interrupting the person; the tab still switches.
        }
    }

    [RelayCommand]
    private void SelectTab(string tab) => SelectedTab = tab;

    [RelayCommand]
    private void NextTab()
    {
        var i = Tabs.Select(t => t.Key).ToList().IndexOf(SelectedTab);
        SelectedTab = Tabs[(i + 1) % Tabs.Count].Key;
    }

    partial void OnNewMessagesCountChanged(int value)
    {
        S.Badges.NewTimelineMessages = value;
        OnPropertyChanged(nameof(NewMessagesText));
        OnPropertyChanged(nameof(HasNewMessages));
    }

    protected override Task OnLoadedAsync(Page<Message> firstPage)
    {
        ClearNew();
        return Task.CompletedTask;
    }

    private void ClearNew()
    {
        _newIds.Clear();
        _caughtUp = 0;
        NewMessagesCount = 0;
    }

    private void UpdateNewCount() => NewMessagesCount = Math.Max(_newIds.Count, _caughtUp);

    /// <summary>
    /// The pill: loads the newest page and inserts the messages that aren't shown yet above the
    /// current ones, so the list (and the scroll position the view keeps) isn't replaced.
    /// </summary>
    [RelayCommand]
    public Task ShowNewMessagesAsync() => RunAsync(async () =>
    {
        var want = Math.Clamp(Math.Max(PageSize, NewMessagesCount), 1, 100);
        var page = await S.Timeline.GetAsync(SelectedTab, new PageRequest(want));
        var known = Items.Select(i => i.Id).ToHashSet();
        var fresh = page.Data.Where(m => !known.Contains(m.Id)).ToList();
        for (var i = fresh.Count - 1; i >= 0; i--) Items.Insert(0, S.Wrap(fresh[i]));
        ClearNew();
        OnPropertyChanged(nameof(IsEmpty));
    });

    private void OnTimelineNew(object? sender, (string MessageId, string AuthorId) e)
    {
        if (Find(e.MessageId) is not null) return;
        if (_newIds.Add(e.MessageId)) UpdateNewCount();
    }

    /// <summary>After a (re)connect: ask how many arrived since the newest message shown.</summary>
    private void OnCatchUp(object? sender, EventArgs e) => _ = CheckForUpdatesAsync();

    public async Task CheckForUpdatesAsync()
    {
        var newest = Items.FirstOrDefault()?.Id;
        if (newest is null || !IsLoaded) return;
        try
        {
            var updates = await S.Timeline.GetUpdatesAsync(newest, SelectedTab);
            _caughtUp = (int)updates.Count;
            UpdateNewCount();
        }
        catch (ApiException)
        {
        }
    }

    private void StartPolling()
    {
        _pollCts?.Cancel();
        var cts = _pollCts = new CancellationTokenSource();
        _ = PollAsync(cts.Token);
    }

    /// <summary>Timer polling only while realtime is unavailable and Home is shown.</summary>
    private async Task PollAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(PollInterval, ct); }
            catch (OperationCanceledException) { return; }
            if (S.Session.RealtimeState != RealtimeState.Connected) await CheckForUpdatesAsync();
        }
    }

    /// <summary>My own new message goes straight to the top (no pill).</summary>
    protected override void OnPosted(object? sender, Message message)
    {
        if (_newIds.Remove(message.Id)) UpdateNewCount();
        if (message.Status != "published" || Find(message.Id) is not null || !IsLoaded) return;
        if (message.Kind == "reply" && S.Session.Settings?.Resolved.ShowRepliesInTimeline != true) return;
        if (SelectedTab == "followers") return;
        if (SelectedTab == "everything" && message.Visibility != "public") return;
        Items.Insert(0, S.Wrap(message));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSession.Me) || S.MyId == _loadedFor) return;
        // Account switched or signed out: start over next time Home is shown.
        Items.Clear();
        IsLoaded = false;
        ClearNew();
        Composer.ResetForAccount();
    }
}
