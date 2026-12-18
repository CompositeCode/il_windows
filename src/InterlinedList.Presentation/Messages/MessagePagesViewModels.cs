using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.Messages;

/// <summary>Drafts (spec §6.5): continue in the composer, publish (now or scheduled), delete.</summary>
public sealed partial class DraftsViewModel(MessageServices services) : MessageListViewModel(services)
{
    protected override Task<Page<Message>> FetchAsync(PageRequest page) => S.Drafts.GetDraftsAsync(page);

    protected override Task OnLoadedAsync(Page<Message> firstPage)
    {
        S.Badges.Drafts = (int)(firstPage.PageInfo.Total ?? (HasMore ? Math.Max(Items.Count, S.Badges.Drafts) : Items.Count));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Edit(MessageItemViewModel draft) =>
        S.Navigation.NavigateTo(Pages.Compose, ComposeParameter.ContinueDraft(draft.Message));

    [RelayCommand]
    private Task PublishAsync(MessageItemViewModel draft) => PublishCoreAsync(draft, null);

    /// <summary>Publishes the draft at a later time (it moves to Scheduled).</summary>
    public Task PublishAtAsync(MessageItemViewModel draft, DateTimeOffset when) => PublishCoreAsync(draft, when);

    private Task PublishCoreAsync(MessageItemViewModel draft, DateTimeOffset? when) => RunAsync(async () =>
    {
        var published = await S.Drafts.PublishAsync(draft.Id, when);
        Items.Remove(draft);
        S.Badges.Drafts = Math.Max(0, S.Badges.Drafts - 1);
        if (published.Status == "scheduled")
        {
            S.Badges.Scheduled++;
            _ = S.RefreshPlanAsync();
            StatusMessage = "Scheduled.";
        }
        else
        {
            StatusMessage = "Published.";
        }
        OnPropertyChanged(nameof(IsEmpty));
        S.RaisePosted(published);
    });

    [RelayCommand]
    private async Task DeleteAsync(MessageItemViewModel draft)
    {
        if (!await S.Dialogs.ConfirmAsync("Delete draft?", "This draft will be deleted.", "Delete", "Cancel", destructive: true)) return;
        if (await RunAsync(() => S.Drafts.DeleteAsync(draft.Id)))
        {
            Items.Remove(draft);
            S.Badges.Drafts = Math.Max(0, S.Badges.Drafts - 1);
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>A message moved back to drafts (Cancel on the Scheduled page) shows up here.</summary>
    protected override void OnUpdated(object? sender, Message message)
    {
        base.OnUpdated(sender, message);
        if (message.Status == "draft" && Find(message.Id) is null && IsLoaded)
        {
            Items.Insert(0, S.Wrap(message));
            OnPropertyChanged(nameof(IsEmpty));
        }
        else if (message.Status != "draft" && Find(message.Id) is not null)
        {
            Remove(message.Id);
        }
    }
}

/// <summary>A day in the scheduled agenda.</summary>
public sealed record ScheduledDay(DateTime Date, IReadOnlyList<MessageItemViewModel> Items)
{
    public string Label => Date.ToString("dddd, MMMM d");
}

/// <summary>
/// Scheduled (spec §6.5): date filters, agenda grouped by day, change time, Publish now, Cancel
/// (back to drafts), and the Free plan usage line ("1 of 2 scheduled").
/// </summary>
public sealed partial class ScheduledViewModel : MessageListViewModel
{
    public ScheduledViewModel(MessageServices services) : base(services)
    {
        Items.CollectionChanged += (_, _) => RebuildAgenda();
    }

    [ObservableProperty] private DateTimeOffset? _from;
    [ObservableProperty] private DateTimeOffset? _to;
    [ObservableProperty] private bool _isCalendarView;
    [ObservableProperty] private IReadOnlyList<ScheduledDay> _agenda = [];

    /// <summary>"1 of 2 scheduled" on the Free plan; null on Standard.</summary>
    public string? UsageText
    {
        get
        {
            var plan = S.Session.Plan;
            if (plan is null || plan.Plan != "free" || plan.FreeLimits.ScheduledMessages <= 0) return null;
            return $"{plan.Usage.ScheduledMessages} of {plan.FreeLimits.ScheduledMessages} scheduled";
        }
    }

    public bool IsAtLimit => S.Session.Plan is { Plan: "free" } p && p.FreeLimits.ScheduledMessages > 0
                             && p.Usage.ScheduledMessages >= p.FreeLimits.ScheduledMessages;

    public string? UpgradeUrl => S.Session.Plan?.UpgradeUrl;

    protected override Task<Page<Message>> FetchAsync(PageRequest page) => S.Drafts.GetScheduledAsync(From, To, page);

    protected override async Task OnLoadedAsync(Page<Message> firstPage)
    {
        if (From is null && To is null)
            S.Badges.Scheduled = (int)(firstPage.PageInfo.Total ?? (HasMore ? Math.Max(Items.Count, S.Badges.Scheduled) : Items.Count));
        await S.RefreshPlanAsync();
        NotifyUsage();
    }

    private void NotifyUsage()
    {
        OnPropertyChanged(nameof(UsageText));
        OnPropertyChanged(nameof(IsAtLimit));
        OnPropertyChanged(nameof(UpgradeUrl));
    }

    private void RebuildAgenda() =>
        Agenda = Items.Where(i => i.ScheduledAt is not null)
            .GroupBy(i => i.ScheduledAt!.Value.ToLocalTime().Date)
            .OrderBy(g => g.Key)
            .Select(g => new ScheduledDay(g.Key, g.OrderBy(i => i.ScheduledAt).ToList()))
            .ToList();

    /// <summary>Calendar view: show one day.</summary>
    public Task ShowDayAsync(DateTimeOffset day)
    {
        var start = new DateTimeOffset(day.Date, day.Offset);
        From = start;
        To = start.AddDays(1);
        return RefreshAsync();
    }

    [RelayCommand]
    private Task ClearFilterAsync()
    {
        From = null;
        To = null;
        return RefreshAsync();
    }

    [RelayCommand]
    private Task PublishNowAsync(MessageItemViewModel item) => RunAsync(async () =>
    {
        var published = await S.Messages.PublishNowAsync(item.Id);
        Items.Remove(item);
        S.Badges.Scheduled = Math.Max(0, S.Badges.Scheduled - 1);
        S.RaisePosted(published);
        StatusMessage = "Published.";
        await AfterChangeAsync();
    });

    /// <summary>Cancel: the message goes back to Drafts.</summary>
    [RelayCommand]
    private Task CancelAsync(MessageItemViewModel item) => RunAsync(async () =>
    {
        var draft = await S.Messages.UnscheduleAsync(item.Id);
        Items.Remove(item);
        S.Badges.Scheduled = Math.Max(0, S.Badges.Scheduled - 1);
        S.Badges.Drafts++;
        S.RaiseUpdated(draft);
        StatusMessage = "Moved back to drafts.";
        await AfterChangeAsync();
    });

    /// <summary>Changes the time (<c>PATCH /v1/messages/{id}</c> with <c>scheduled_at</c>).</summary>
    public Task RescheduleAsync(MessageItemViewModel item, DateTimeOffset when) => RunAsync(async () =>
    {
        var response = await S.Messages.EditAsync(item.Id, new Dictionary<string, object?>
        {
            ["scheduled_at"] = when.ToUniversalTime().ToString("O"),
        }, null);
        item.Apply(response.Value);
        RebuildAgenda();
    });

    /// <summary>Changes the cross-post targets saved for publish time.</summary>
    public Task SetCrossPostTargetsAsync(MessageItemViewModel item, IEnumerable<string> accountIds) => RunAsync(async () =>
    {
        var response = await S.Messages.EditAsync(item.Id, new Dictionary<string, object?>
        {
            ["syndication"] = new CrossPostPlan { Targets = accountIds.Select(id => new CrossPostTarget(id)).ToList() },
        }, null);
        item.Apply(response.Value);
    });

    private async Task AfterChangeAsync()
    {
        OnPropertyChanged(nameof(IsEmpty));
        await S.RefreshPlanAsync();
        NotifyUsage();
    }

    /// <summary>A message scheduled from the composer or a draft appears here.</summary>
    protected override void OnPosted(object? sender, Message message)
    {
        if (message.Status != "scheduled" || Find(message.Id) is not null || !IsLoaded) return;
        Items.Add(S.Wrap(message));
        OnPropertyChanged(nameof(IsEmpty));
        _ = AfterChangeAsync();
    }
}

/// <summary>Bookmarks (spec §6.6). Removing a bookmark removes the card.</summary>
public sealed partial class BookmarksViewModel(MessageServices services) : MessageListViewModel(services)
{
    protected override Task<Page<Message>> FetchAsync(PageRequest page) => S.Messages.GetBookmarksAsync(page);

    protected override void OnBookmarkChanged(object? sender, (string MessageId, bool Bookmarked) e)
    {
        base.OnBookmarkChanged(sender, e);
        if (!e.Bookmarked) Remove(e.MessageId);
    }
}

/// <summary>A hashtag page (spec §6.1) with Follow tag, followed tags and trending tags.</summary>
public sealed partial class TagViewModel(MessageServices services) : MessageListViewModel(services)
{
    [ObservableProperty] private string _tag = "";
    [ObservableProperty] private bool _isFollowing;

    public string Title => "#" + Tag;

    public ObservableCollection<string> FollowedTags { get; } = new();
    public ObservableCollection<TrendingTagsDataItem> Trending { get; } = new();

    public string FollowButtonText => IsFollowing ? "Following" : "Follow tag";

    partial void OnTagChanged(string value) => OnPropertyChanged(nameof(Title));

    partial void OnIsFollowingChanged(bool value) => OnPropertyChanged(nameof(FollowButtonText));

    protected override Task<Page<Message>> FetchAsync(PageRequest page) => S.Tags.GetMessagesAsync(Tag, page);

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is string tag) Tag = TagsClient.Normalize(tag);
        StartListening();
        await Task.WhenAll(RefreshAsync(), LoadFollowsAsync(), LoadTrendingAsync());
    }

    private Task LoadFollowsAsync() => RunAsync(async () =>
    {
        var follows = await S.Tags.GetFollowsAsync();
        FollowedTags.Clear();
        foreach (var f in follows) FollowedTags.Add(f.Tag);
        IsFollowing = FollowedTags.Contains(Tag, StringComparer.OrdinalIgnoreCase);
    }, showBusy: false);

    private Task LoadTrendingAsync() => RunAsync(async () =>
    {
        var trending = await S.Tags.GetTrendingAsync();
        Trending.Clear();
        foreach (var t in trending.Data) Trending.Add(t);
    }, showBusy: false);

    [RelayCommand]
    private Task ToggleFollowAsync() => RunAsync(async () =>
    {
        if (IsFollowing)
        {
            await S.Tags.UnfollowAsync(Tag);
            IsFollowing = false;
            FollowedTags.Remove(Tag);
        }
        else
        {
            await S.Tags.FollowAsync(Tag);
            IsFollowing = true;
            if (!FollowedTags.Contains(Tag)) FollowedTags.Add(Tag);
        }
    }, showBusy: false);

    [RelayCommand]
    private Task OpenTagAsync(string tag)
    {
        Tag = TagsClient.Normalize(tag);
        IsFollowing = FollowedTags.Contains(Tag, StringComparer.OrdinalIgnoreCase);
        return RefreshAsync();
    }
}
