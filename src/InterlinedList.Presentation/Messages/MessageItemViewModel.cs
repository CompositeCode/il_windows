using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>
/// One message card (spec §6.1): content, content warning, media, counts and the viewer's state,
/// with every card action — reply, dig, push, push &amp; comment, bookmark, copy link/embed,
/// report, edit, delete, create list, cross-post status.
/// </summary>
public sealed partial class MessageItemViewModel : ViewModelBase
{
    private readonly MessageServices _s;
    private IReadOnlyList<MdBlock>? _blocks;

    public MessageItemViewModel(Message message, MessageServices services)
    {
        _s = services;
        Message = message;
        Load(message);
    }

    public static IReadOnlyList<ReportReason> ReportReasons { get; } =
    [
        new("spam", "Spam"),
        new("harassment", "Harassment"),
        new("misinformation", "Misinformation"),
        new("inappropriate", "Inappropriate"),
        new("illegal", "Illegal"),
        new("other", "Other"),
    ];

    public Message Message { get; private set; }

    public string Id => Message.Id;

    // ── Display ──

    public string AuthorDisplayName => string.IsNullOrWhiteSpace(Message.Author.DisplayName) ? Message.Author.Handle : Message.Author.DisplayName;
    public string AuthorHandle => "@" + Message.Author.Handle;
    public string? AvatarUrl => Message.Author.AvatarUrl;
    public string Content => Message.Content;
    /// <summary>The content as Markdown blocks for native rendering.</summary>
    public IReadOnlyList<MdBlock> ContentBlocks => _blocks ??= MessageMarkdown.Parse(Message.Content);
    public string? ContentHtml => Message.ContentHtml;
    public string? ContentWarning => Message.ContentWarning;
    public bool HasContentWarning => !string.IsNullOrWhiteSpace(Message.ContentWarning);
    public bool IsContentVisible => !HasContentWarning || IsContentRevealed;
    public string ContentWarningButtonText => IsContentRevealed ? "Hide" : "Show";
    public string Kind => Message.Kind;
    public string Status => Message.Status;
    public bool IsDraft => Message.Status == "draft";
    public bool IsScheduled => Message.Status == "scheduled";
    public bool IsReply => Message.Kind == "reply";
    public bool IsPushOfOther => Message.Kind == "push";
    public DateTimeOffset Timestamp => Message.PublishedAt ?? Message.ScheduledAt ?? Message.CreatedAt;
    /// <summary>The absolute time shown on hover, in the person's time zone.</summary>
    public string AbsoluteTime => ToUserTime(Timestamp).ToString("f");
    public DateTimeOffset? ScheduledAt => Message.ScheduledAt;
    public string? ScheduledAtText => Message.ScheduledAt is { } t ? ToUserTime(t).ToString("f") : null;
    public string Visibility => Message.Visibility;
    public bool IsPublic => Message.Visibility == "public";
    public string VisibilityLabel => Message.Visibility switch
    {
        "public" => "Public",
        "followers" => "Followers only",
        "private" => "Only me",
        "org" => "Organisation",
        _ => Message.Visibility,
    };
    public string VisibilityGlyph => Message.Visibility switch
    {
        "public" => "",     // Globe
        "followers" => "",  // People
        _ => "",            // Lock
    };
    public bool IsEdited => Message.Edited;
    public string? PushedByText => Message.PushedBy is { } p
        ? $"{p.User.DisplayName} pushed" + (p.Others > 0 ? $" and {p.Others} others" : "")
        : null;
    public string? ReplyingToText => IsReply && Message.ParentId is not null ? "Reply" : null;
    public IReadOnlyList<MessageMediaView> Media { get; private set; } = [];
    public bool HasMedia => Media.Count > 0;
    public IReadOnlyList<LinkCardView> LinkCards { get; private set; } = [];
    public bool HasLinkCards => LinkCards.Count > 0 && (_s.Session.Settings?.Resolved.LinkPreviews ?? true);
    public QuotedMessageView? Quoted { get; private set; }
    public bool HasQuoted => Quoted is not null;
    public IReadOnlyList<string> Tags => Message.Tags.Select(t => "#" + t.Display).ToList();
    public string Route => Message.Route;
    public Uri WebUrl => new(LinkRouter.WebBase, string.IsNullOrEmpty(Message.Route) ? $"/@{Message.Author.Handle}/m/{Message.Id}" : Message.Route);

    public bool IsOwn => _s.MyId is { } me && me == Message.Author.Id;
    public bool CanEdit => IsOwn && Message.Kind != "push" && Message.Status != "deleted";
    public bool CanDelete => IsOwn && Message.Status != "deleted";
    public bool CanReport => !IsOwn;
    public bool CanCopyEmbed => IsPublic && Message.Status == "published";
    public bool CanPushMessage => IsPublic && Message.Status == "published";

    // Gating (spec §5.3): actions stay visible but disabled with a reason.
    public bool CanReply => Gate(Actions.Reply).Allowed && Message.Status == "published";
    public bool CanDig => Gate(Actions.Dig).Allowed && Message.Status == "published";
    public bool CanPush => Gate(Actions.Push).Allowed && CanPushMessage;
    public bool CanBookmark => Gate(Actions.Bookmark).Allowed && Message.Status == "published";
    public string? ReplyDisabledReason => Gate(Actions.Reply).Explanation;
    public string? PushDisabledReason => CanPushMessage ? Gate(Actions.Push).Explanation : "Only public messages can be pushed.";

    // ── Viewer state and counts ──

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsContentVisible), nameof(ContentWarningButtonText))]
    private bool _isContentRevealed;
    [ObservableProperty] private bool _isDug;
    [ObservableProperty] private bool _isPushed;
    [ObservableProperty] private bool _isBookmarked;
    [ObservableProperty] private long _digs;
    [ObservableProperty] private long _replies;
    [ObservableProperty] private long _pushes;
    [ObservableProperty] private long _quotes;
    [ObservableProperty] private bool _isDeleted;
    [ObservableProperty] private bool _hasReported;
    [ObservableProperty] private string? _externalCountsText;

    public ObservableCollection<SyndicationStatusViewModel> Syndication { get; } = new();
    public bool HasSyndication => Syndication.Count > 0;
    public bool IsCrossPosted => Syndication.Any(s => s.Status is "posted" or "pending");

    public ObservableCollection<EditHistoryEntry> EditHistory { get; } = new();

    /// <summary>Replaces the message after an edit, publish or reload.</summary>
    public void Apply(Message message)
    {
        Message = message;
        Load(message);
        OnPropertyChanged(string.Empty);
    }

    private void Load(Message m)
    {
        _blocks = null;
        IsDug = m.Viewer?.Dug ?? false;
        IsPushed = m.Viewer?.Pushed ?? false;
        IsBookmarked = m.Viewer?.Bookmarked ?? false;
        Digs = m.Counts.Digs;
        Replies = m.Counts.Replies;
        Pushes = m.Counts.Pushes;
        Quotes = m.Counts.Quotes;
        IsDeleted = m.Status == "deleted";
        Media = m.Media.Select(x => new MessageMediaView(x.Id, x.Kind, x.Url, x.PreviewUrl, x.AltText, x.DurationSeconds)).ToList();
        LinkCards = m.LinkCards.Select(c => new LinkCardView(c.FinalUrl ?? c.Url, c.Title, c.Description, c.SiteName, c.ImageUrl)).ToList();
        Quoted = QuotedMessageView.From(m.Subject);
        ApplyExternalCounts(m.ExternalCounts);
        Syndication.Clear();
        foreach (var e in m.Syndication ?? [])
            Syndication.Add(new SyndicationStatusViewModel(e.JobId, e.AccountId, e.Platform, e.Status, e.ErrorCode, e.ExternalUrl, e.TargetName));
    }

    private Gate Gate(string action) => _s.Session.Gate.Check(action);

    private DateTimeOffset ToUserTime(DateTimeOffset t)
    {
        var zone = _s.Session.Settings?.Global.Timezone ?? _s.Session.Me?.Timezone;
        try
        {
            if (zone is not null) return TimeZoneInfo.ConvertTime(t, TimeZoneInfo.FindSystemTimeZoneById(zone));
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
        }
        return t.ToLocalTime();
    }

    // ── Realtime ──

    public void ApplyDigs(long digs) => Digs = digs;

    public void ApplyExternalCounts(MessageExternalCounts? counts) =>
        ExternalCountsText = counts is null ? null
            : $"Elsewhere: {counts.Likes} likes · {counts.Reposts} reposts · {counts.Replies} replies";

    public void ApplyLinkCard(MessageLinkCardsItem card)
    {
        Message.LinkCards.RemoveAll(c => c.Url == card.Url);
        Message.LinkCards.Add(card);
        LinkCards = Message.LinkCards.Select(c => new LinkCardView(c.FinalUrl ?? c.Url, c.Title, c.Description, c.SiteName, c.ImageUrl)).ToList();
        OnPropertyChanged(nameof(LinkCards));
        OnPropertyChanged(nameof(HasLinkCards));
    }

    public void ApplySyndication(SyndicationUpdate update)
    {
        var entry = Syndication.FirstOrDefault(s => s.JobId == update.JobId)
                    ?? Syndication.FirstOrDefault(s => s.AccountId == update.AccountId);
        if (entry is null)
        {
            entry = new SyndicationStatusViewModel(update.JobId, update.AccountId, update.Platform, update.Status, update.ErrorCode, update.Url, null);
            Syndication.Add(entry);
        }
        else
        {
            entry.Apply(update.Status, update.ErrorCode, update.Url, update.JobId);
        }
        OnPropertyChanged(nameof(HasSyndication));
        OnPropertyChanged(nameof(IsCrossPosted));
    }

    // ── Actions ──

    [RelayCommand]
    private void ToggleContentWarning() => IsContentRevealed = !IsContentRevealed;

    [RelayCommand]
    private void OpenThread() => _s.Navigation.NavigateTo(Pages.Thread, Id);

    [RelayCommand]
    private void Reply() => _s.Navigation.NavigateTo(Pages.Compose, ComposeParameter.ReplyTo(Message));

    /// <summary>Push &amp; Comment opens the composer in quote mode.</summary>
    [RelayCommand]
    private void PushAndComment() => _s.Navigation.NavigateTo(Pages.Compose, ComposeParameter.QuoteOf(Message));

    [RelayCommand]
    private void OpenTag(string tag) => _s.Navigation.NavigateTo(Pages.Tag, tag.TrimStart('#'));

    [RelayCommand]
    private void OpenAuthor() => _s.Navigation.NavigateTo(Pages.Profile, Message.Author.Handle);

    /// <summary>I Dig! — optimistic: the count changes at once and is corrected by the server's answer.</summary>
    [RelayCommand]
    private async Task ToggleDigAsync()
    {
        var wasDug = IsDug;
        var before = Digs;
        IsDug = !wasDug;
        Digs = Math.Max(0, before + (wasDug ? -1 : 1));
        var ok = await RunAsync(async () =>
        {
            var state = wasDug ? await _s.Messages.UndigAsync(Id) : await _s.Messages.DigAsync(Id);
            IsDug = state.Dug;
            Digs = state.Digs;
        }, showBusy: false);
        if (!ok)
        {
            IsDug = wasDug;
            Digs = before;
        }
    }

    [RelayCommand]
    private async Task TogglePushAsync()
    {
        var wasPushed = IsPushed;
        var before = Pushes;
        IsPushed = !wasPushed;
        Pushes = Math.Max(0, before + (wasPushed ? -1 : 1));
        var ok = await RunAsync(async () =>
        {
            if (wasPushed) await _s.Messages.UnpushAsync(Id);
            else await _s.Messages.PushAsync(Id);
        }, showBusy: false);
        if (!ok)
        {
            IsPushed = wasPushed;
            Pushes = before;
        }
        else
        {
            StatusMessage = wasPushed ? "Push removed." : "Pushed.";
        }
    }

    [RelayCommand]
    private async Task ToggleBookmarkAsync()
    {
        var was = IsBookmarked;
        IsBookmarked = !was;
        var ok = await RunAsync(async () =>
        {
            if (was) await _s.Messages.UnbookmarkAsync(Id);
            else await _s.Messages.BookmarkAsync(Id);
        }, showBusy: false);
        if (!ok) IsBookmarked = was;
        else _s.RaiseBookmarkChanged(Id, !was);
    }

    /// <summary>Copies the message's <c>route</c> on the website.</summary>
    [RelayCommand]
    private void CopyLink()
    {
        _s.Clipboard.SetText(WebUrl.ToString());
        StatusMessage = "Link copied.";
    }

    /// <summary>Copies the Links guide embed snippet (public messages only).</summary>
    [RelayCommand]
    private void CopyEmbed()
    {
        if (!CanCopyEmbed) return;
        _s.Clipboard.SetText(EmbedCode);
        StatusMessage = "Embed code copied.";
    }

    public string EmbedCode => EmbedSnippet.Build(Id, WebUrl, Message.Content, AuthorDisplayName, Message.Author.Handle, Message.PublishedAt ?? Message.CreatedAt);

    /// <summary>Reports someone else's message. Re-reporting updates the earlier report.</summary>
    [RelayCommand]
    private Task ReportAsync(ReportRequest request) => RunAsync(async () =>
    {
        var updating = HasReported;
        await _s.Messages.ReportAsync(Id, request.Reason, request.Detail);
        HasReported = true;
        StatusMessage = updating ? "Your report was updated." : "Thanks. We'll review this message.";
    });

    /// <summary>The Delete dialog's text, including the cross-post rule (spec §6.4).</summary>
    public string DeleteConfirmationText
    {
        get
        {
            var text = "This message will be removed now and purged after 30 days. Replies stay, under a \"deleted\" placeholder.";
            if (IsCrossPosted || Message.Syndication is { Count: > 0 })
                text += " It was cross-posted: the copies on other networks are always deleted too.";
            return text;
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!CanDelete) return;
        if (!await _s.Dialogs.ConfirmAsync("Delete message?", DeleteConfirmationText, "Delete", "Cancel", destructive: true)) return;
        if (await RunAsync(() => _s.Messages.DeleteAsync(Id)))
        {
            IsDeleted = true;
            _s.RaiseDeleted(Id);
        }
    }

    /// <summary>Create from… with this message as the source (spec §9).</summary>
    [RelayCommand]
    private void CreateListFromMessage() =>
        _s.Navigation.NavigateTo(Pages.CreateFrom, CreateFromSource.Messages(Id));

    /// <summary>Loads the edited badge's history flyout.</summary>
    [RelayCommand]
    private Task LoadEditHistoryAsync() => RunAsync(async () =>
    {
        var edits = await _s.Messages.GetEditsAsync(Id);
        EditHistory.Clear();
        EditHistory.Add(new EditHistoryEntry(edits.Current.Content, Message.ContentWarning, ParseTime(edits.Current.EditedAt), true));
        foreach (var e in edits.Data)
            EditHistory.Add(new EditHistoryEntry(e.Content, e.ContentWarning, ParseTime(e.EditedAt), false));
    });

    /// <summary>Starts editing: loads the latest version and its ETag.</summary>
    public async Task<EditMessageViewModel?> BeginEditAsync()
    {
        if (!CanEdit) return null;
        var editor = new EditMessageViewModel(this, _s);
        return await editor.LoadAsync() ? editor : null;
    }

    /// <summary>Re-reads the cross-post jobs (View cross-post status).</summary>
    [RelayCommand]
    private Task RefreshSyndicationAsync() => RunAsync(async () =>
    {
        var jobs = await _s.Messages.GetSyndicationAsync(Id);
        Syndication.Clear();
        foreach (var j in jobs)
            Syndication.Add(new SyndicationStatusViewModel(j.JobId, j.AccountId, j.Platform, j.Status, j.ErrorCode, j.ExternalUrl, j.TargetName));
        OnPropertyChanged(nameof(HasSyndication));
        OnPropertyChanged(nameof(IsCrossPosted));
    });

    [RelayCommand]
    private Task RetrySyndicationAsync(SyndicationStatusViewModel job) => RunAsync(async () =>
    {
        if (job.JobId is null) return;
        await _s.Messages.RetrySyndicationAsync(Id, job.JobId);
        job.Apply("pending", null, null);
        OnPropertyChanged(nameof(IsCrossPosted));
    });

    /// <summary>Asks the networks for fresh engagement counts (≤ every 10 minutes).</summary>
    [RelayCommand]
    private Task RefreshExternalCountsAsync() => RunAsync(async () =>
    {
        var result = await _s.Messages.RefreshExternalCountsAsync(Id);
        StatusMessage = result.Queued ? "Refreshing counts from other networks…"
            : result.NextRefreshAt is { } next && DateTimeOffset.TryParse(next, out var at)
                ? $"Counts are fresh. You can refresh again after {ToUserTime(at):t}."
                : "Counts are fresh.";
    });

    [RelayCommand]
    private Task RefreshLinkPreviewsAsync() => RunAsync(async () =>
    {
        await _s.Messages.RefreshLinkPreviewsAsync(Id);
        StatusMessage = "Refreshing link previews…";
    });

    [RelayCommand]
    private Task OpenLinkAsync(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? _s.Launcher.OpenAsync(uri) : Task.CompletedTask;

    private static DateTimeOffset? ParseTime(string? s) => DateTimeOffset.TryParse(s, out var t) ? t : null;

    /// <summary>The error code of the last failed action, for tests.</summary>
    public string? LastErrorCode => LastError?.Code;
}
