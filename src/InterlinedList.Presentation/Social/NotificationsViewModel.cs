using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>One row of the inbox.</summary>
public sealed partial class NotificationItem : ObservableObject
{
    public NotificationItem(Notification model) => Apply(model);

    public Notification Model { get; private set; } = null!;

    public string Id => Model.Id;
    public string Category => SocialText.CategoryOf(Model.Category);
    public string CategoryLabel => SocialText.CategoryLabel(Category);
    public string Glyph => SocialText.CategoryGlyph(Category);
    public string Title => Model.Title;
    public string? Body => Model.Body;
    public string Route => Model.Route;
    public DateTimeOffset CreatedAt => Model.CreatedAt;
    public string? Excerpt => Model.Subject?.Excerpt;

    /// <summary>"Ada Lovelace and 4 others" from up to three actors and <c>actor_count</c>.</summary>
    public string ActorsText
    {
        get
        {
            var actors = Model.Actors;
            if (actors.Count == 0) return "";
            var total = Math.Max(actors.Count, (int)(Model.ActorCount ?? actors.Count));
            var first = actors[0].DisplayName is { Length: > 0 } n ? n : "@" + actors[0].Handle;
            return total switch
            {
                1 => first,
                2 when actors.Count > 1 => $"{first} and {Name(actors[1])}",
                _ => $"{first} and {total - 1} others",
            };
        }
    }

    [ObservableProperty] private string _state = "unread";

    public bool IsUnread => State == "unread";
    public bool IsArchived => State == "archived";

    partial void OnStateChanged(string value)
    {
        OnPropertyChanged(nameof(IsUnread));
        OnPropertyChanged(nameof(IsArchived));
    }

    public void Apply(Notification model)
    {
        Model = model;
        State = model.State;
        OnPropertyChanged(string.Empty);
    }

    private static string Name(NotificationActorsItem a) => a.DisplayName is { Length: > 0 } n ? n : "@" + a.Handle;
}

public sealed record FilterOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The notifications inbox (spec §13): paged list with state and category filters, mark
/// read/unread/archive, Mark all read, the unread badge, and opening a notification's route.
/// A singleton, so new notifications arrive while the page isn't showing.
/// </summary>
public sealed partial class NotificationsViewModel : ViewModelBase
{
    private readonly NotificationsClient _client;
    private readonly NotificationCenter _center;
    private readonly LinkNavigator _links;
    private string? _cursor;
    private bool _loaded;
    private int _generation;

    public NotificationsViewModel(NotificationsClient client, NotificationCenter center, LinkNavigator links, Badges badges)
    {
        _client = client;
        _center = center;
        _links = links;
        Badges = badges;
        _center.Created += (_, hint) => _ = OnCreatedAsync(hint);
        CategoryOptions = [new FilterOption(null, "All categories"), .. SocialText.Categories.Select(c => new FilterOption(c, SocialText.CategoryLabel(c)))];
    }

    public Badges Badges { get; }

    public ObservableCollection<NotificationItem> Items { get; } = new();

    public IReadOnlyList<FilterOption> StateOptions { get; } =
    [
        new(null, "Inbox"),
        new("unread", "Unread"),
        new("read", "Read"),
        new("archived", "Archived"),
    ];

    public IReadOnlyList<FilterOption> CategoryOptions { get; }

    /// <summary><c>null</c> (inbox: unread and read), <c>unread</c>, <c>read</c> or <c>archived</c>.</summary>
    [ObservableProperty] private string? _stateFilter;
    [ObservableProperty] private string? _categoryFilter;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isEmpty;

    partial void OnStateFilterChanged(string? value) => _ = ReloadIfLoadedAsync();
    partial void OnCategoryFilterChanged(string? value) => _ = ReloadIfLoadedAsync();

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        await RefreshAsync();
        await _center.RefreshCountsAsync();
    }

    private Task ReloadIfLoadedAsync() => _loaded ? RefreshAsync() : Task.CompletedTask;

    [RelayCommand]
    public Task RefreshAsync() => RunAsync(async () =>
    {
        var generation = ++_generation;
        var page = await _client.ListAsync(StateFilter, CategoryFilter, PageRequest.First());
        if (generation != _generation) return; // a newer filter's load wins
        Items.Clear();
        Append(page);
        _loaded = true;
    });

    [RelayCommand]
    private Task LoadMoreAsync() => _cursor is null ? Task.CompletedTask : RunAsync(async () =>
    {
        Append(await _client.ListAsync(StateFilter, CategoryFilter, new PageRequest(25, _cursor)));
    });

    [RelayCommand]
    private Task MarkReadAsync(NotificationItem item) => SetStateAsync(item, "read");

    [RelayCommand]
    private Task MarkUnreadAsync(NotificationItem item) => SetStateAsync(item, "unread");

    [RelayCommand]
    private Task ArchiveAsync(NotificationItem item) => SetStateAsync(item, "archived");

    [RelayCommand]
    private Task MarkAllReadAsync() => RunAsync(async () =>
    {
        var result = await _client.MarkReadAsync();
        foreach (var item in Items.Where(i => i.IsUnread)) item.State = "read";
        if (StateFilter == "unread") Items.Clear();
        UpdateEmpty();
        StatusMessage = result.UpdatedCount == 1 ? "Marked 1 notification read." : $"Marked {result.UpdatedCount} notifications read.";
        Badges.UnreadNotifications = 0;
        await _center.RefreshCountsAsync();
    });

    /// <summary>Opens the notification's route in-app (marking it read first).</summary>
    [RelayCommand]
    private async Task OpenAsync(NotificationItem item)
    {
        if (item.IsUnread) await SetStateAsync(item, "read", keepInList: true);
        if (!string.IsNullOrEmpty(item.Route)) await _links.TryOpenAsync(item.Route);
    }

    private Task SetStateAsync(NotificationItem item, string state, bool keepInList = false) => RunAsync(async () =>
    {
        var updated = await _client.SetStateAsync(item.Id, state);
        item.Apply(updated);
        if (!keepInList && !Matches(item)) Items.Remove(item);
        UpdateEmpty();
        await _center.RefreshCountsAsync();
    }, showBusy: false);

    private bool Matches(NotificationItem item) =>
        StateFilter is null ? item.State is "unread" or "read" : item.State == StateFilter;

    /// <summary>A realtime hint arrived: fetch the newest page and put anything new on top.</summary>
    private async Task OnCreatedAsync(NotificationHint hint)
    {
        if (!_loaded) return;
        if (StateFilter is "read" or "archived") return;
        if (CategoryFilter is not null && CategoryFilter != hint.Category) return;
        await RunAsync(async () =>
        {
            var page = await _client.ListAsync(StateFilter, CategoryFilter, PageRequest.First());
            var known = Items.Select(i => i.Id).ToHashSet();
            var fresh = page.Data.Where(n => !known.Contains(n.Id)).ToList();
            for (var i = fresh.Count - 1; i >= 0; i--) Items.Insert(0, new NotificationItem(fresh[i]));
            UpdateEmpty();
        }, showBusy: false);
    }

    private void Append(Page<Notification> page)
    {
        foreach (var n in page.Data) Items.Add(new NotificationItem(n));
        _cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        HasMore = _cursor is not null;
        UpdateEmpty();
    }

    private void UpdateEmpty() => IsEmpty = Items.Count == 0;
}
