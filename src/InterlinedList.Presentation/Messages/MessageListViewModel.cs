using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>
/// A cursor-paged list of message cards that stays in step with actions taken elsewhere
/// (edits, deletes, cross-post updates, counts) through <see cref="MessageServices"/>.
/// </summary>
public abstract partial class MessageListViewModel : ViewModelBase
{
    protected readonly MessageServices S;
    private string? _cursor;
    private bool _listening;

    protected MessageListViewModel(MessageServices services) => S = services;

    public ObservableCollection<MessageItemViewModel> Items { get; } = new();

    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isLoaded;

    public bool IsEmpty => IsLoaded && Items.Count == 0;

    /// <summary>Messages per page: Preferences "Messages per page" (10–100, default 20).</summary>
    protected virtual int PageSize => (int)Math.Clamp(S.Session.Settings?.Resolved.MessagesPerPage ?? 20, 1, 100);

    protected abstract Task<Page<Message>> FetchAsync(PageRequest page);

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        StartListening();
        await RefreshAsync();
    }

    public override void OnNavigatedFrom() => StopListening();

    [RelayCommand]
    public Task RefreshAsync() => RunAsync(async () =>
    {
        var page = await FetchAsync(new PageRequest(PageSize));
        Items.Clear();
        foreach (var m in page.Data) Items.Add(S.Wrap(m));
        _cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        HasMore = _cursor is not null;
        IsLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
        await OnLoadedAsync(page);
    });

    [RelayCommand]
    public Task LoadMoreAsync() => _cursor is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var page = await FetchAsync(new PageRequest(PageSize, _cursor));
        var known = Items.Select(i => i.Id).ToHashSet();
        foreach (var m in page.Data.Where(m => !known.Contains(m.Id))) Items.Add(S.Wrap(m));
        _cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        HasMore = _cursor is not null;
    });

    protected virtual Task OnLoadedAsync(Page<Message> firstPage) => Task.CompletedTask;

    public MessageItemViewModel? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    protected void Remove(string id)
    {
        if (Find(id) is { } item) Items.Remove(item);
        OnPropertyChanged(nameof(IsEmpty));
    }

    // ── Keeping in step ──

    protected void StartListening()
    {
        if (_listening) return;
        _listening = true;
        S.Posted += OnPosted;
        S.Updated += OnUpdated;
        S.Deleted += OnDeleted;
        S.BookmarkChanged += OnBookmarkChanged;
        S.SyndicationUpdated += OnSyndicationUpdated;
        S.CountsUpdated += OnCountsUpdated;
        S.ExternalCountsUpdated += OnExternalCounts;
        S.LinkCardReady += OnLinkCard;
    }

    protected void StopListening()
    {
        if (!_listening) return;
        _listening = false;
        S.Posted -= OnPosted;
        S.Updated -= OnUpdated;
        S.Deleted -= OnDeleted;
        S.BookmarkChanged -= OnBookmarkChanged;
        S.SyndicationUpdated -= OnSyndicationUpdated;
        S.CountsUpdated -= OnCountsUpdated;
        S.ExternalCountsUpdated -= OnExternalCounts;
        S.LinkCardReady -= OnLinkCard;
    }

    protected virtual void OnPosted(object? sender, Message message) { }

    protected virtual void OnUpdated(object? sender, Message message)
    {
        if (Find(message.Id) is { } item && !ReferenceEquals(item.Message, message)) item.Apply(message);
    }

    protected virtual void OnDeleted(object? sender, string id) => Remove(id);

    protected virtual void OnBookmarkChanged(object? sender, (string MessageId, bool Bookmarked) e)
    {
        if (Find(e.MessageId) is { } item) item.IsBookmarked = e.Bookmarked;
    }

    private void OnSyndicationUpdated(object? sender, SyndicationUpdate e) => Find(e.MessageId)?.ApplySyndication(e);

    private void OnCountsUpdated(object? sender, (string MessageId, long Digs) e) => Find(e.MessageId)?.ApplyDigs(e.Digs);

    private void OnExternalCounts(object? sender, (string MessageId, MessageExternalCounts Counts) e) =>
        Find(e.MessageId)?.ApplyExternalCounts(e.Counts);

    private void OnLinkCard(object? sender, (string MessageId, MessageLinkCardsItem Card) e) => Find(e.MessageId)?.ApplyLinkCard(e.Card);
}
