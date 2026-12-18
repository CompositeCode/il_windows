using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>One row of a thread: a message or a "deleted" placeholder, at a reply depth.</summary>
public sealed class ThreadEntryViewModel
{
    public ThreadEntryViewModel(string id, MessageItemViewModel? item, int depth, bool hasMoreReplies, int maxDepth)
    {
        Id = id;
        Item = item;
        Depth = depth;
        HasMoreReplies = hasMoreReplies;
        ShowContinueThread = hasMoreReplies && depth >= maxDepth;
    }

    public string Id { get; }
    /// <summary>Null for a deleted message (its replies stay).</summary>
    public MessageItemViewModel? Item { get; }
    public bool IsDeleted => Item is null;
    public int Depth { get; }
    /// <summary>Indent for the view (24 px a level, capped).</summary>
    public double Indent => Math.Min(Depth, 6) * 24;
    public bool HasMoreReplies { get; }
    /// <summary>Beyond the deepest level shown: "Continue thread →" opens this reply's own thread.</summary>
    public bool ShowContinueThread { get; }
}

/// <summary>
/// A thread (spec §6.3): ancestors, the message, nested replies to depth 6 with "Continue
/// thread", paging of long reply lists, an inline reply composer, and live updates from
/// <c>msg/{id}</c> (always granted through <c>msg/*</c>).
/// </summary>
public sealed partial class ThreadViewModel : ViewModelBase
{
    private readonly MessageServices _s;
    private IDisposable? _tracking;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private string? _repliesCursor;
    private bool _listening;

    public ThreadViewModel(MessageServices services, ComposerViewModel composer)
    {
        _s = services;
        Composer = composer;
    }

    public ComposerViewModel Composer { get; }

    [ObservableProperty] private string? _messageId;
    [ObservableProperty] private MessageItemViewModel? _focus;
    [ObservableProperty] private bool _hasMoreReplies;
    [ObservableProperty] private bool _hasNewReplies;
    [ObservableProperty] private bool _notFound;

    public ObservableCollection<ThreadEntryViewModel> Ancestors { get; } = new();
    public ObservableCollection<ThreadEntryViewModel> Replies { get; } = new();

    public int MaxDepth => (int)(_s.Session.Limits?.Limits.ThreadDepth is > 0 and var d ? d : 6);

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        var id = parameter switch
        {
            string s => s,
            Message m => m.Id,
            MessageItemViewModel i => i.Id,
            _ => null,
        };
        if (id is null) return;
        Listen(true);
        Composer.Activate();
        await LoadAsync(id);
    }

    public override void OnNavigatedFrom()
    {
        Listen(false);
        Composer.Deactivate();
        _ = Composer.FlushDraftAsync();
        _tracking?.Dispose();
        _tracking = null;
    }

    public async Task LoadAsync(string id)
    {
        if (MessageId != id)
        {
            _tracking?.Dispose();
            MessageId = id;
            _tracking = _s.Session.Track("msg/" + id);
        }
        await ReloadAsync();
    }

    /// <summary>Reloads the thread; overlapping reloads (a reply event and my own post) run one after the other.</summary>
    [RelayCommand]
    private async Task ReloadAsync()
    {
        await _reloadGate.WaitAsync();
        try { await RunAsync(ReloadCoreAsync); }
        finally { _reloadGate.Release(); }
    }

    private async Task ReloadCoreAsync()
    {
        if (MessageId is null) return;
        Core.Models.Thread thread;
        try
        {
            thread = await _s.Messages.GetThreadAsync(MessageId);
        }
        catch (Core.Errors.ApiException e) when (e.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        {
            NotFound = true;
            throw;
        }
        NotFound = false;
        HasNewReplies = false;

        Ancestors.Clear();
        foreach (var a in thread.Ancestors) Ancestors.Add(Entry(a, 0));

        var focus = MessageServices.ToMessage(thread.Message);
        if (Focus is null || Focus.Id != focus.Id)
        {
            Focus = _s.Wrap(focus);
            await Composer.InitializeAsync(ComposeParameter.ReplyTo(focus));
        }
        else
        {
            Focus.Apply(focus);
        }

        Replies.Clear();
        foreach (var r in thread.Replies) AddReply(r, 1);
        _repliesCursor = null;
        HasMoreReplies = Focus.Replies > thread.Replies.Count;
    }

    private ThreadEntryViewModel Entry(JsonElement element, int depth)
    {
        var id = element.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
        var hasMore = element.TryGetProperty("has_more_replies", out var hm) && hm.ValueKind == JsonValueKind.True;
        if (element.TryGetProperty("deleted", out var d) && d.ValueKind == JsonValueKind.True)
            return new ThreadEntryViewModel(id, null, depth, hasMore, MaxDepth);
        var message = IlJson.Deserialize<Message>(element)!;
        var item = message.Status == "deleted" ? null : _s.Wrap(message);
        return new ThreadEntryViewModel(id, item, depth, hasMore, MaxDepth);
    }

    /// <summary>Flattens nested replies, depth first, so the view can indent each by its depth.</summary>
    private void AddReply(JsonElement element, int depth)
    {
        if (element.TryGetProperty("depth", out var dEl) && dEl.TryGetInt32(out var serverDepth)) depth = serverDepth;
        Replies.Add(Entry(element, depth));
        if (element.TryGetProperty("replies", out var nested) && nested.ValueKind == JsonValueKind.Array)
            foreach (var child in nested.EnumerateArray()) AddReply(child, depth + 1);
    }

    /// <summary>Pages through direct replies the thread didn't include (<c>GET /v1/messages/{id}/replies</c>).</summary>
    [RelayCommand]
    private Task LoadMoreRepliesAsync() => RunAsync(async () =>
    {
        if (MessageId is null) return;
        var page = await _s.Messages.GetRepliesAsync(MessageId, new PageRequest(50, _repliesCursor));
        var known = Replies.Select(r => r.Id).ToHashSet();
        foreach (var m in page.Data.Where(m => !known.Contains(m.Id)))
            Replies.Add(new ThreadEntryViewModel(m.Id, _s.Wrap(m), 1, m.Counts.Replies > 0, MaxDepth));
        _repliesCursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        HasMoreReplies = _repliesCursor is not null;
    });

    [RelayCommand]
    private Task ContinueThreadAsync(ThreadEntryViewModel entry)
    {
        _s.Navigation.NavigateTo(Pages.Thread, entry.Id);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenAncestor(ThreadEntryViewModel entry) => _s.Navigation.NavigateTo(Pages.Thread, entry.Id);

    public MessageItemViewModel? FindItem(string id) =>
        Focus?.Id == id ? Focus
        : Replies.Concat(Ancestors).FirstOrDefault(r => r.Id == id)?.Item;

    // ── Live updates ──

    private void Listen(bool on)
    {
        if (on == _listening) return;
        _listening = on;
        if (on)
        {
            _s.ReplyCreated += OnReplyCreated;
            _s.CountsUpdated += OnCountsUpdated;
            _s.ExternalCountsUpdated += OnExternalCounts;
            _s.LinkCardReady += OnLinkCard;
            _s.SyndicationUpdated += OnSyndication;
            _s.Posted += OnPosted;
            _s.Deleted += OnDeleted;
            _s.Updated += OnUpdated;
        }
        else
        {
            _s.ReplyCreated -= OnReplyCreated;
            _s.CountsUpdated -= OnCountsUpdated;
            _s.ExternalCountsUpdated -= OnExternalCounts;
            _s.LinkCardReady -= OnLinkCard;
            _s.SyndicationUpdated -= OnSyndication;
            _s.Posted -= OnPosted;
            _s.Deleted -= OnDeleted;
            _s.Updated -= OnUpdated;
        }
    }

    private void OnReplyCreated(object? sender, (string ParentId, string ReplyId) e)
    {
        if (e.ParentId != MessageId || Replies.Any(r => r.Id == e.ReplyId)) return;
        HasNewReplies = true;
        _ = ReloadAsync();
    }

    private void OnCountsUpdated(object? sender, (string MessageId, long Digs) e) => FindItem(e.MessageId)?.ApplyDigs(e.Digs);

    private void OnExternalCounts(object? sender, (string MessageId, MessageExternalCounts Counts) e) =>
        FindItem(e.MessageId)?.ApplyExternalCounts(e.Counts);

    private void OnLinkCard(object? sender, (string MessageId, MessageLinkCardsItem Card) e) => FindItem(e.MessageId)?.ApplyLinkCard(e.Card);

    private void OnSyndication(object? sender, SyndicationUpdate e) => FindItem(e.MessageId)?.ApplySyndication(e);

    /// <summary>My reply in this thread: reload to place it in its branch.</summary>
    private void OnPosted(object? sender, Message message)
    {
        if (message.Kind != "reply" || message.ParentId is null) return;
        if (message.ParentId == MessageId || Replies.Any(r => r.Id == message.ParentId)) _ = ReloadAsync();
    }

    private void OnDeleted(object? sender, string id)
    {
        if (id == MessageId || Replies.Any(r => r.Id == id)) _ = ReloadAsync();
    }

    private void OnUpdated(object? sender, Message message)
    {
        if (FindItem(message.Id) is { } item && !ReferenceEquals(item.Message, message)) item.Apply(message);
    }
}
