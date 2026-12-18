using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Core.Text;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>
/// The composer (spec §6.2), inline on Home, in a thread, or as the Compose page: live counter,
/// cross-post limits and split preview, visibility, extra tags, content warning, schedule,
/// media with alt text, draft autosave, reply/quote modes and capability gating.
/// </summary>
public sealed partial class ComposerViewModel : ViewModelBase
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif"];
    private static readonly string[] VideoExtensions = [".mp4", ".m4v", ".mov", ".webm"];

    private readonly MessageServices _s;
    private readonly MediaClient _media;
    private readonly MediaUploader _uploader;
    private readonly IFilePicker _files;
    private readonly SemaphoreSlim _draftGate = new(1, 1);
    private CancellationTokenSource? _autosaveCts;
    private CancellationTokenSource? _previewCts;
    private string? _idempotencyKey;
    private bool _loading;
    private bool _active;
    private bool _accountsLoaded;
    private string? _pendingPreviewUrl;
    private (int Start, int End, char Trigger)? _token;

    public ComposerViewModel(MessageServices services, MediaClient media, MediaUploader uploader, IFilePicker files)
    {
        _s = services;
        _media = media;
        _uploader = uploader;
        _files = files;
        MediaItems.CollectionChanged += (_, _) => Revalidate();
    }

    /// <summary>Idle time before a draft autosave (spec: 2 s).</summary>
    public TimeSpan AutosaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Idle time before asking for the split preview and link preview.</summary>
    public TimeSpan PreviewDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Whether the composer stands alone (Compose page): after posting it goes back.</summary>
    public bool IsStandalone { get; set; }

    // ── Fields ──

    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _visibility = "public";
    [ObservableProperty] private string? _contentWarning;
    [ObservableProperty] private string _extraTags = "";
    [ObservableProperty] private bool _isScheduleEnabled;
    [ObservableProperty] private DateTimeOffset? _scheduleDate;
    [ObservableProperty] private TimeSpan _scheduleTime = new(9, 0, 0);
    [ObservableProperty] private DateTimeOffset? _scheduledAt;
    [ObservableProperty] private bool _linkedinLinkAsFirstComment;
    [ObservableProperty] private bool _includeLinkPreview = true;
    [ObservableProperty] private LinkCardView? _linkPreview;
    [ObservableProperty] private bool _isPosting;
    [ObservableProperty] private string? _draftId;
    [ObservableProperty] private string? _draftStatus;
    [ObservableProperty] private string? _validationMessage;
    [ObservableProperty] private string? _gateMessage;
    [ObservableProperty] private string? _splitSummary;
    [ObservableProperty] private string? _scheduleLimitMessage;
    [ObservableProperty] private ComposeMode _mode = ComposeMode.Post;
    [ObservableProperty] private string? _contextText;
    [ObservableProperty] private Message? _lastPosted;
    [ObservableProperty] private bool _wasReplayed;

    public string? ParentId { get; private set; }
    public string? SubjectId { get; private set; }

    public ObservableCollection<ComposerMediaItem> MediaItems { get; } = new();
    public ObservableCollection<CrossPostTargetViewModel> CrossPostTargets { get; } = new();
    public ObservableCollection<TagSuggestion> TagSuggestions { get; } = new();
    public ObservableCollection<UserMini> PeopleSuggestions { get; } = new();
    public ObservableCollection<SplitPreviewTargetsItem> SplitTargets { get; } = new();

    public IReadOnlyList<VisibilityOption> VisibilityOptions { get; } =
    [
        new("public", "Public", true),
        new("followers", "Followers", true),
        new("private", "Only me", true),
    ];

    // ── Derived ──

    public int CharacterCount => MessageText.Length(Text);

    /// <summary>The person's max length (Preferences, 100–5,000), defaulting to <c>/v1/limits</c>.</summary>
    public long MaxLength => (long)(_s.Session.Settings?.Resolved.MessageSoftLimit
                                    ?? (long?)_s.Session.Limits?.Limits.MessageLength.SoftDefault ?? 666);

    public long Remaining => MaxLength - CharacterCount;
    public bool IsOverLimit => CharacterCount > MaxLength;
    public string CounterText => $"{CharacterCount} / {MaxLength}";

    public IEnumerable<CrossPostTargetViewModel> SelectedTargets =>
        CanCrossPost ? CrossPostTargets.Where(t => t.IsSelected) : [];

    /// <summary>Cross-posting needs public visibility and the <c>syndicate</c> capability.</summary>
    public bool CanCrossPost => Visibility == "public" && _s.Session.Gate.Can(Actions.Syndicate);

    public bool HasCrossPostTargets => CrossPostTargets.Count > 0;

    /// <summary>The tightest limit among the selected cross-post targets, if any.</summary>
    public long? TightestTargetLimit => SelectedTargets.Select(t => (long?)t.CharLimit).Min();

    public string? TightestTargetText => SelectedTargets.OrderBy(t => t.CharLimit).FirstOrDefault() is { } t
        ? $"{t.PlatformLabel}: {t.CharLimit}" : null;

    /// <summary>Longer than a target allows: it will be split into a thread there.</summary>
    public bool WillSplit => TightestTargetLimit is { } limit && CharacterCount > limit;

    public bool HasLinkedinTarget => SelectedTargets.Any(t => t.Platform == "linkedin");

    public bool IsReply => Mode == ComposeMode.Reply;
    public bool IsQuote => Mode == ComposeMode.Quote;

    /// <summary>Replies can't be scheduled (the option is hidden).</summary>
    public bool CanSchedule => Mode != ComposeMode.Reply;

    public bool IsScheduling => CanSchedule && IsScheduleEnabled && ScheduledAt is not null;

    public string PostButtonText => IsReply ? "Reply" : IsScheduling ? "Schedule" : "Post";

    public bool HasMedia => MediaItems.Count > 0;

    public long MaxImages => (long)(_s.Session.Limits?.Limits.ImagesPerMessage is > 0 and var n ? n : 8);
    public long MaxExtraTags => (long)(_s.Session.Limits?.Limits.ExtraTagsPerMessage is > 0 and var n ? n : 10);
    public long MaxContentWarning => (long)(_s.Session.Limits?.Limits.ContentWarningMaxChars is > 0 and var n ? n : 200);
    public long MaxAltText => (long)(_s.Session.Limits?.Limits.AltTextMaxChars is > 0 and var n ? n : 1500);

    private string GateAction => Mode == ComposeMode.Reply ? Actions.Reply : Actions.PostMessage;

    // ── Lifecycle ──

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        IsStandalone = true;
        Activate();
        await InitializeAsync(parameter as ComposeParameter);
    }

    public override void OnNavigatedFrom()
    {
        Deactivate();
        _ = FlushDraftAsync();
    }

    /// <summary>Starts listening for link preview events (hosts call this when shown).</summary>
    public void Activate()
    {
        if (_active) return;
        _active = true;
        _s.LinkPreviewReady += OnLinkPreviewReady;
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _s.LinkPreviewReady -= OnLinkPreviewReady;
    }

    /// <summary>Loads defaults (visibility, cross-post targets) and applies the mode or draft.</summary>
    public async Task InitializeAsync(ComposeParameter? parameter = null)
    {
        _loading = true;
        try
        {
            Visibility = _s.Session.Settings?.Resolved.DefaultVisibility is "public" or "followers" or "private"
                ? _s.Session.Settings.Resolved.DefaultVisibility! : "public";
            IncludeLinkPreview = _s.Session.Settings?.Resolved.LinkPreviews ?? true;
            if (parameter is not null) ApplyParameter(parameter);
        }
        finally
        {
            _loading = false;
        }
        await LoadCrossPostTargetsAsync();
        Revalidate();
    }

    private void ApplyParameter(ComposeParameter p)
    {
        if (p.Draft is { } draft)
        {
            DraftId = draft.Id;
            Text = draft.Content;
            ContentWarning = draft.ContentWarning;
            Visibility = draft.Visibility is "public" or "followers" or "private" ? draft.Visibility : Visibility;
            var inline = MessageText.Hashtags(draft.Content).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ExtraTags = string.Join(", ", draft.Tags.Where(t => !inline.Contains(t.Tag)).Select(t => t.Display));
            IncludeLinkPreview = draft.LinkPreview ?? IncludeLinkPreview;
            MediaItems.Clear();
            foreach (var m in draft.Media)
                MediaItems.Add(new ComposerMediaItem(m.Id, m.Kind, m.Kind == "video" ? "video/mp4" : "image/jpeg", 0)
                {
                    MediaId = m.Id, Url = m.PreviewUrl ?? m.Url, Status = "ready", AltText = m.AltText ?? "", SavedAltText = m.AltText,
                });
            if (draft.Kind == "reply" && draft.ParentId is not null) SetMode(ComposeMode.Reply, draft.ParentId, null, "Replying");
            else if (draft.Kind == "quote" && draft.SubjectId is not null) SetMode(ComposeMode.Quote, null, draft.SubjectId, "Quoting a message");
            DraftStatus = "Draft";
            return;
        }
        switch (p.Mode)
        {
            case ComposeMode.Reply when p.Target is { } parent:
                SetReply(parent);
                break;
            case ComposeMode.Quote when p.Target is { } subject:
                SetQuote(subject);
                break;
        }
    }

    /// <summary>Reply composer: <c>kind: "reply"</c> with <c>parent_id</c>.</summary>
    public void SetReply(Message parent) =>
        SetMode(ComposeMode.Reply, parent.Id, null, $"Replying to @{parent.Author.Handle}");

    /// <summary>Quote (Push &amp; Comment): <c>kind: "quote"</c> with <c>subject_id</c>.</summary>
    public void SetQuote(Message subject) =>
        SetMode(ComposeMode.Quote, null, subject.Id, $"Quoting @{subject.Author.Handle}: {Excerpt(subject.Content)}");

    private void SetMode(ComposeMode mode, string? parentId, string? subjectId, string? context)
    {
        Mode = mode;
        ParentId = parentId;
        SubjectId = subjectId;
        ContextText = context;
        if (mode == ComposeMode.Reply) IsScheduleEnabled = false;
        OnPropertyChanged(nameof(IsReply));
        OnPropertyChanged(nameof(IsQuote));
        OnPropertyChanged(nameof(CanSchedule));
        OnPropertyChanged(nameof(PostButtonText));
        Revalidate();
    }

    private static string Excerpt(string s) => s.Length <= 80 ? s : s[..80] + "…";

    private async Task LoadCrossPostTargetsAsync()
    {
        if (_accountsLoaded) return;
        try
        {
            var accounts = await _s.Messages.GetCrossPostAccountsAsync();
            var defaults = _s.Session.Settings?.Resolved.DefaultSyndicationTargets ?? [];
            CrossPostTargets.Clear();
            foreach (var a in accounts.Where(a => a.Platform is "mastodon" or "bluesky" or "linkedin" or "x" && a.Health is "ok" or "expiring_soon"))
            {
                var selected = defaults.Count > 0 ? defaults.Contains(a.Id) : a.IsDefault;
                CrossPostTargets.Add(new CrossPostTargetViewModel(a, selected, OnTargetsChanged));
            }
            _accountsLoaded = true;
        }
        catch (ApiException)
        {
            // Without integrations the composer still posts; cross-posting is just unavailable.
        }
        OnPropertyChanged(nameof(HasCrossPostTargets));
        OnTargetsChanged();
    }

    // ── Change handling ──

    partial void OnTextChanged(string value)
    {
        _idempotencyKey = null; // a different message is a different action
        Revalidate();
        SchedulePreviews();
        ScheduleAutosave();
    }

    partial void OnVisibilityChanged(string value)
    {
        _idempotencyKey = null;
        OnTargetsChanged();
        ScheduleAutosave();
    }

    partial void OnContentWarningChanged(string? value) { _idempotencyKey = null; Revalidate(); ScheduleAutosave(); }

    partial void OnExtraTagsChanged(string value) { _idempotencyKey = null; Revalidate(); ScheduleAutosave(); }

    partial void OnIsScheduleEnabledChanged(bool value)
    {
        if (value && ScheduledAt is null) ScheduleDate ??= DateTimeOffset.Now.Date.AddDays(1);
        UpdateScheduledAt();
        Revalidate();
    }

    partial void OnScheduleDateChanged(DateTimeOffset? value) => UpdateScheduledAt();

    partial void OnScheduleTimeChanged(TimeSpan value) => UpdateScheduledAt();

    partial void OnScheduledAtChanged(DateTimeOffset? value)
    {
        _idempotencyKey = null;
        OnPropertyChanged(nameof(IsScheduling));
        OnPropertyChanged(nameof(PostButtonText));
        Revalidate();
    }

    /// <summary>Date and time pickers are in the person's time zone (Preferences).</summary>
    private void UpdateScheduledAt()
    {
        if (_loading) return;
        if (!IsScheduleEnabled || ScheduleDate is not { } date) return;
        var local = date.Date + ScheduleTime;
        var zone = UserZone();
        ScheduledAt = new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private TimeZoneInfo UserZone()
    {
        var id = _s.Session.Settings?.Global.Timezone ?? _s.Session.Me?.Timezone;
        try { return id is null ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }

    private void OnTargetsChanged()
    {
        _idempotencyKey = null;
        OnPropertyChanged(nameof(CanCrossPost));
        OnPropertyChanged(nameof(TightestTargetLimit));
        OnPropertyChanged(nameof(TightestTargetText));
        OnPropertyChanged(nameof(WillSplit));
        OnPropertyChanged(nameof(HasLinkedinTarget));
        SchedulePreviews();
    }

    /// <summary>Recomputes counters, validation and gating; enables or disables Post.</summary>
    public void Revalidate()
    {
        OnPropertyChanged(nameof(CharacterCount));
        OnPropertyChanged(nameof(Remaining));
        OnPropertyChanged(nameof(IsOverLimit));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(MaxLength));
        OnPropertyChanged(nameof(WillSplit));
        OnPropertyChanged(nameof(HasMedia));
        OnPropertyChanged(nameof(IsScheduling));
        OnPropertyChanged(nameof(PostButtonText));

        var gate = _s.Session.Gate.Check(GateAction);
        GateMessage = gate.Allowed ? null : gate.Reason switch
        {
            "email_unverified" => IsReply ? "Verify your email to reply." : "Verify your email to post.",
            "standing_restricted" => "Your account is restricted to reading, so you can't post.",
            _ => gate.Explanation,
        };
        ValidationMessage = Validate();
        ScheduleLimitMessage = IsScheduling ? ScheduleLimit() : null;
        PostCommand.NotifyCanExecuteChanged();
    }

    private string? Validate()
    {
        if (IsOverLimit) return $"Your message is {CharacterCount - MaxLength} characters over your limit of {MaxLength}.";
        var tags = MessageText.ParseExtraTags(ExtraTags);
        if (tags.Count > MaxExtraTags) return $"Use up to {MaxExtraTags} extra tags.";
        if (tags.FirstOrDefault(t => t.Length > 64) is { } longTag) return $"The tag \"{longTag}\" is too long.";
        if ((ContentWarning?.Length ?? 0) > MaxContentWarning) return $"Keep the content warning to {MaxContentWarning} characters.";
        if (MediaItems.FirstOrDefault(m => m.AltText.Length > MaxAltText) is { } alt) return $"Alt text for {alt.Name} is longer than {MaxAltText} characters.";
        if (MediaItems.Any(m => m.IsFailed)) return "Remove the attachment that failed to upload.";
        if (IsScheduling && ScheduledAt is { } at && at < DateTimeOffset.UtcNow.AddSeconds(30)) return "Pick a time in the future.";
        return null;
    }

    /// <summary>"Free plan: 2 of 2 scheduled messages used" — said before the person tries (spec §5.3).</summary>
    private string? ScheduleLimit()
    {
        var plan = _s.Session.Plan;
        if (plan is null || plan.Plan != "free") return null;
        var limit = plan.FreeLimits.ScheduledMessages;
        var used = plan.Usage.ScheduledMessages;
        if (limit <= 0 || used < limit) return null;
        return $"Free plan: {used} of {limit} scheduled messages used. Upgrade to Standard to schedule more.";
    }

    private bool CanPost() =>
        !IsPosting
        && GateMessage is null
        && ValidationMessage is null
        && (Text.Trim().Length > 0 || MediaItems.Count > 0)
        && !MediaItems.Any(m => m.IsUploading);

    // ── Posting ──

    /// <summary>
    /// <c>POST /v1/messages</c> with an <c>Idempotency-Key</c> that is kept for retries of the same
    /// message (a lost response is replayed, not posted twice) and passes <c>draft_id</c> so the
    /// autosaved draft is consumed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPost))]
    private async Task PostAsync()
    {
        _autosaveCts?.Cancel();
        await _draftGate.WaitAsync();
        IsPosting = true;
        ErrorMessage = null;
        StatusMessage = null;
        PostCommand.NotifyCanExecuteChanged();
        try
        {
            await SaveAltTextAsync();
            var request = BuildRequest();
            request.DraftId = DraftId;
            if (IsScheduling) request.ScheduledAt = ScheduledAt!.Value.ToUniversalTime();
            _idempotencyKey ??= IdempotencyKey.New();

            var response = await _s.Messages.ComposeAsync(request, _idempotencyKey);
            _idempotencyKey = null;
            WasReplayed = response.Headers.TryGetValue("Idempotent-Replayed", out var r) && r == "true";
            var posted = MessageServices.ToMessage(response.Value);
            LastPosted = posted;
            if (DraftId is not null) _s.Badges.Drafts = Math.Max(0, _s.Badges.Drafts - 1);
            if (posted.Status == "scheduled")
            {
                _s.Badges.Scheduled++;
                StatusMessage = $"Scheduled for {TimeZoneInfo.ConvertTime(posted.ScheduledAt ?? ScheduledAt!.Value, UserZone()):f}.";
                _ = _s.RefreshPlanAsync();
            }
            else
            {
                StatusMessage = IsReply ? "Reply posted." : "Posted.";
            }
            Reset();
            _s.RaisePosted(posted);
            if (IsStandalone)
            {
                if (_s.Navigation.CanGoBack) _s.Navigation.GoBack();
                else _s.Navigation.NavigateTo(Pages.Home);
            }
        }
        catch (ApiException e)
        {
            // Keep the key when the server may have posted it (network, 5xx, still running).
            var retryable = e.Is(ErrorCodes.Network) || (int)e.Status >= 500 || e.Is(ErrorCodes.IdempotencyInProgress) || (int)e.Status == 0;
            if (!retryable) _idempotencyKey = null;
            ErrorMessage = e.Is(ErrorCodes.RateLimited) && e.RetryAfter is { } wait && wait > TimeSpan.Zero
                ? $"You can post again in {ErrorPresenter.Humanize(wait)}."
                : ErrorPresenter.Describe(e);
            if (e.Is(ErrorCodes.LimitReached) || e.Is(ErrorCodes.PlanRequired)) _ = _s.RefreshPlanAsync();
        }
        finally
        {
            IsPosting = false;
            _draftGate.Release();
            PostCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Clears the fields after posting; reply/quote mode stays for the next reply.</summary>
    public void Reset()
    {
        _loading = true;
        try
        {
            _autosaveCts?.Cancel();
            Text = "";
            ContentWarning = null;
            ExtraTags = "";
            IsScheduleEnabled = false;
            ScheduleDate = null;
            ScheduledAt = null;
            MediaItems.Clear();
            DraftId = null;
            DraftStatus = null;
            LinkPreview = null;
            SplitSummary = null;
            SplitTargets.Clear();
            _idempotencyKey = null;
            if (Mode == ComposeMode.Quote) SetMode(ComposeMode.Post, null, null, null);
        }
        finally
        {
            _loading = false;
        }
        Revalidate();
    }

    /// <summary>After an account switch: forget the other account's draft and cross-post accounts.</summary>
    public void ResetForAccount()
    {
        Reset();
        SetMode(ComposeMode.Post, null, null, null);
        CrossPostTargets.Clear();
        _accountsLoaded = false;
        OnPropertyChanged(nameof(HasCrossPostTargets));
    }

    private ComposeRequest BuildRequest()
    {
        var targets = SelectedTargets.Select(t => new CrossPostTarget(t.Id)).ToList();
        var tags = MessageText.ParseExtraTags(ExtraTags);
        return new ComposeRequest
        {
            Content = Text,
            Tags = tags.Count > 0 ? tags : null,
            Visibility = Visibility,
            ContentWarning = string.IsNullOrWhiteSpace(ContentWarning) ? null : ContentWarning.Trim(),
            Kind = Mode switch { ComposeMode.Reply => "reply", ComposeMode.Quote => "quote", _ => "post" },
            ParentId = ParentId,
            SubjectId = SubjectId,
            MediaIds = MediaItems.Where(m => m.MediaId is not null).Select(m => m.MediaId!).ToList() is { Count: > 0 } ids ? ids : null,
            Syndication = targets.Count > 0 ? new CrossPostPlan { Targets = targets, LinkedinLinkAsFirstComment = LinkedinLinkAsFirstComment && HasLinkedinTarget } : null,
            LinkPreview = IncludeLinkPreview ? null : false,
        };
    }

    // ── Drafts autosave ──

    private void ScheduleAutosave()
    {
        if (_loading || IsPosting) return;
        _autosaveCts?.Cancel();
        if (Text.Trim().Length == 0 && MediaItems.Count == 0) return;
        var cts = _autosaveCts = new CancellationTokenSource();
        _ = AutosaveAfterDelayAsync(cts.Token);
    }

    private async Task AutosaveAfterDelayAsync(CancellationToken ct)
    {
        try { await Task.Delay(AutosaveDelay, ct); }
        catch (OperationCanceledException) { return; }
        await SaveDraftCoreAsync(ct);
    }

    /// <summary>Saves now (used when leaving the page with unsaved typing).</summary>
    public async Task FlushDraftAsync()
    {
        if (_autosaveCts is not { IsCancellationRequested: false } pending) return;
        pending.Cancel();
        await SaveDraftCoreAsync(CancellationToken.None);
    }

    [RelayCommand]
    private Task SaveDraftAsync() => SaveDraftCoreAsync(CancellationToken.None);

    /// <summary>Creates the draft (<c>POST /v1/me/drafts</c>) the first time, then <c>PATCH</c>es it.</summary>
    private async Task SaveDraftCoreAsync(CancellationToken ct)
    {
        await _draftGate.WaitAsync(CancellationToken.None);
        try
        {
            if (ct.IsCancellationRequested || (Text.Trim().Length == 0 && MediaItems.Count == 0)) return;
            var request = BuildRequest();
            if (DraftId is null)
            {
                var draft = await _s.Drafts.CreateAsync(request);
                DraftId = draft.Id;
                _s.Badges.Drafts++;
            }
            else
            {
                await _s.Drafts.UpdateAsync(DraftId, new Dictionary<string, object?>
                {
                    ["content"] = request.Content,
                    ["tags"] = request.Tags ?? [],
                    ["visibility"] = request.Visibility,
                    ["content_warning"] = request.ContentWarning,
                    ["media_ids"] = request.MediaIds ?? [],
                    ["syndication"] = request.Syndication,
                    ["link_preview"] = IncludeLinkPreview,
                });
            }
            DraftStatus = $"Draft saved {DateTimeOffset.Now:t}";
        }
        catch (ApiException e)
        {
            DraftStatus = "Couldn't save the draft: " + ErrorPresenter.Describe(e);
        }
        finally
        {
            _draftGate.Release();
        }
    }

    // ── Media ──

    /// <summary>Adds up to 8 images or 1 video, uploading each (presign → upload → ready).</summary>
    [RelayCommand]
    private async Task AddMediaAsync()
    {
        var gate = _s.Session.Gate.Check(Actions.UploadMedia);
        if (!gate.Allowed) { ErrorMessage = gate.Explanation; return; }
        var picked = await _files.PickFilesAsync([.. ImageExtensions, .. VideoExtensions], multiple: true);
        if (picked.Count == 0) return;
        await AddFilesAsync(picked);
    }

    /// <summary>Attaches dropped or pasted files.</summary>
    public async Task AddFilesAsync(IReadOnlyList<PickedFile> files)
    {
        ErrorMessage = null;
        var videos = files.Count(f => MediaUploader.KindFor(f.ContentType) == "video");
        var images = files.Count(f => MediaUploader.KindFor(f.ContentType) == "image");
        var hasVideo = MediaItems.Any(m => m.IsVideo);
        if (files.Count != videos + images) { ErrorMessage = "Attach images or a video."; return; }
        if (videos > 0 && (videos > 1 || images > 0 || MediaItems.Count > 0) || hasVideo && files.Count > 0)
        {
            ErrorMessage = $"Add up to {MaxImages} images or 1 video.";
            return;
        }
        if (MediaItems.Count + images > MaxImages)
        {
            ErrorMessage = $"Add up to {MaxImages} images.";
            return;
        }
        foreach (var file in files)
        {
            if (_uploader.Validate(file) is { } problem) { ErrorMessage = problem; return; }
        }

        var uploads = files.Select(f => (File: f, Item: new ComposerMediaItem(f.Name, MediaUploader.KindFor(f.ContentType), f.ContentType, f.Size))).ToList();
        foreach (var u in uploads) MediaItems.Add(u.Item);
        Revalidate();
        foreach (var (file, item) in uploads)
        {
            try
            {
                var progress = new Progress<double>(p => item.Progress = p);
                var media = await _uploader.UploadAsync(file, "message", progress);
                item.MediaId = media.Id;
                item.Url = media.PreviewUrl ?? media.Url;
                item.SavedAltText = media.AltText;
                item.Status = media.Status;
                if (media.Status != "ready") item.Error = "This file couldn't be processed.";
            }
            catch (ApiException e)
            {
                item.Status = "failed";
                item.Error = ErrorPresenter.Describe(e);
            }
            Revalidate();
        }
        ScheduleAutosave();
    }

    [RelayCommand]
    private void RemoveMedia(ComposerMediaItem item)
    {
        MediaItems.Remove(item);
        _idempotencyKey = null;
        ScheduleAutosave();
    }

    /// <summary>Sends changed alt text (<c>PATCH /v1/media/{id}</c>) before the message references it.</summary>
    private async Task SaveAltTextAsync()
    {
        foreach (var item in MediaItems.Where(m => m.MediaId is not null))
        {
            var alt = string.IsNullOrWhiteSpace(item.AltText) ? null : item.AltText.Trim();
            if (alt == item.SavedAltText) continue;
            await _media.SetAltTextAsync(item.MediaId!, alt);
            item.SavedAltText = alt;
        }
    }

    // ── Split and link previews ──

    private void SchedulePreviews()
    {
        if (_loading) return;
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        _ = PreviewAfterDelayAsync(cts.Token);
    }

    private async Task PreviewAfterDelayAsync(CancellationToken ct)
    {
        try { await Task.Delay(PreviewDelay, ct); }
        catch (OperationCanceledException) { return; }
        await Task.WhenAll(UpdateSplitPreviewAsync(ct), UpdateLinkPreviewAsync(ct));
    }

    /// <summary>"Auto-threads as N parts" from <c>POST /v1/messages:split-preview</c> (debounced).</summary>
    private async Task UpdateSplitPreviewAsync(CancellationToken ct)
    {
        var targets = SelectedTargets.ToList();
        if (!WillSplit || targets.Count == 0)
        {
            SplitSummary = null;
            SplitTargets.Clear();
            return;
        }
        try
        {
            var preview = await _s.Messages.SplitPreviewAsync(Text, targets.Select(t => t.Id), null, ct);
            if (ct.IsCancellationRequested) return;
            SplitTargets.Clear();
            foreach (var t in preview.Targets) SplitTargets.Add(t);
            var threaded = preview.Targets.Where(t => t.PartCount > 1).ToList();
            SplitSummary = threaded.Count == 0 ? null : string.Join("; ", threaded.Select(t =>
                $"Auto-threads as {t.PartCount} parts on {SyndicationStatusViewModel.PlatformName(t.Platform)}"));
        }
        catch (ApiException)
        {
            SplitSummary = $"Longer than {TightestTargetText}; it will be split into a thread there.";
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task UpdateLinkPreviewAsync(CancellationToken ct)
    {
        if (!IncludeLinkPreview || (_s.Session.Settings?.Resolved.LinkPreviews ?? true) == false) return;
        var url = UrlRegex().Match(Text) is { Success: true } m ? m.Value.TrimEnd('.', ',', ')', '!', '?') : null;
        if (url is null)
        {
            LinkPreview = null;
            _pendingPreviewUrl = null;
            return;
        }
        if (LinkPreview?.Url == url || _pendingPreviewUrl == url) return;
        try
        {
            var preview = await _s.Messages.GetLinkPreviewAsync(url, ct);
            if (ct.IsCancellationRequested) return;
            if (preview.Status == "pending")
            {
                _pendingPreviewUrl = url;
                return;
            }
            _pendingPreviewUrl = null;
            LinkPreview = new LinkCardView(preview.FinalUrl ?? preview.Url, preview.Title, preview.Description, preview.SiteName, preview.ImageUrl);
        }
        catch (ApiException)
        {
            LinkPreview = null;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnLinkPreviewReady(object? sender, LinkPreviewReady e)
    {
        if (e.MessageId is not null || e.Url != _pendingPreviewUrl) return;
        _pendingPreviewUrl = null;
        LinkPreview = new LinkCardView(e.Card.FinalUrl ?? e.Card.Url, e.Card.Title, e.Card.Description, e.Card.SiteName, e.Card.ImageUrl);
    }

    [RelayCommand]
    private void RemoveLinkPreview()
    {
        IncludeLinkPreview = false;
        LinkPreview = null;
    }

    // ── Autocomplete ──

    /// <summary>Call as the caret moves: <c>#</c> suggests tags, <c>@</c> suggests people.</summary>
    public async Task UpdateSuggestionsAsync(int caret)
    {
        var tag = MessageText.TokenAt(Text, caret, '#');
        var person = tag is null ? MessageText.TokenAt(Text, caret, '@') : null;
        TagSuggestions.Clear();
        PeopleSuggestions.Clear();
        _token = null;
        try
        {
            if (tag is { Query.Length: > 0 } t)
            {
                _token = (t.Start, caret, '#');
                foreach (var s in await _s.Tags.AutocompleteAsync(t.Query)) TagSuggestions.Add(s);
            }
            else if (person is { Query.Length: > 0 } p)
            {
                _token = (p.Start, caret, '@');
                foreach (var u in await _s.Messages.SearchPeopleAsync(p.Query)) PeopleSuggestions.Add(u);
            }
        }
        catch (ApiException)
        {
            // Suggestions are optional.
        }
    }

    /// <summary>Replaces the word being typed with the chosen tag or handle; returns the new caret.</summary>
    public int AcceptSuggestion(string value)
    {
        if (_token is not { } token) return Text.Length;
        var insert = token.Trigger + value.TrimStart('#', '@') + " ";
        Text = Text[..token.Start] + insert + Text[Math.Min(token.End, Text.Length)..];
        _token = null;
        TagSuggestions.Clear();
        PeopleSuggestions.Clear();
        return token.Start + insert.Length;
    }

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    /// <summary>For tests and diagnostics: whether a retry would reuse the last key.</summary>
    internal string? PendingIdempotencyKey => _idempotencyKey;

    public static string FormatScheduled(DateTimeOffset when) => when.ToString("f", CultureInfo.CurrentCulture);
}
