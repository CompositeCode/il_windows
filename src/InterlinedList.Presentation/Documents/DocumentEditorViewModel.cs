using System.Net;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Documents;

public enum EditorMode
{
    /// <summary>Opening.</summary>
    Loading,
    /// <summary>Co-editing through Yjs in the WebView2 editor (read-only for viewers, comment-only for commenters).</summary>
    Live,
    /// <summary>Editing Markdown, saved with <c>PUT …/content</c> (schema mismatch or no realtime).</summary>
    Markdown,
    /// <summary>A read-only rendering (viewers when live co-editing isn't possible).</summary>
    ReadOnly,
    /// <summary>The document couldn't be opened.</summary>
    Unavailable,
}

public enum SaveStatus { Saved, Saving, NotSaved }

/// <summary>
/// One open document (spec §7.3, §5.7). Loads metadata and <c>/state</c>, checks the schema
/// version and picks Live, Markdown or ReadOnly mode; in Live mode forwards the editor's Yjs
/// updates to <c>POST …/updates</c> (kept and retried until stored), applies <c>doc.update</c>
/// with the watermark gap check, re-fetches <c>/state</c> on catch-up, and relays awareness
/// (≤ 1 publish a second, own echoes ignored). Markdown mode saves with <c>If-Match</c>, re-reading
/// right before writing and merging what others changed.
/// </summary>
public sealed partial class DocumentEditorViewModel : ViewModelBase
{
    public static readonly TimeSpan AwarenessInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly string[] CaretColors = ["#e11d48", "#2563eb", "#16a34a", "#d97706", "#7c3aed", "#0891b2", "#db2777", "#4d7c0f"];

    private readonly DocumentsClient _documents;
    private readonly AppSession _session;
    private readonly DocumentActions _actions;
    private readonly DocumentSchemaCache _schemas;
    private readonly EditorBundleInfo _bundle;
    private readonly PendingDocumentUpdates _pending;
    private readonly MediaUploader _uploader;
    private readonly IFilePicker _files;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly INavigationService _navigation;
    private readonly Func<PublishDialogViewModel> _publish;
    private readonly IDispatcher _dispatcher;
    private readonly TimeProvider _time;
    private readonly object _awarenessGate = new();

    private IEditorBridge? _bridge;
    private bool _bridgeReady;
    private bool _loadSent;
    private DocumentState? _state;
    private readonly List<string> _remoteBeforeLoad = new();
    private IDisposable? _tracking;
    private bool _subscribed;
    private bool _pumping;
    private bool _refetching;
    private bool _refetchAgain;
    private TimeSpan _retryDelay;
    private CancellationTokenSource? _retryCts;
    private CancellationTokenSource? _autoSaveCts;
    private TaskCompletionSource<string>? _markdownRequest;
    private string _baseMarkdown = "";
    private long _version;
    private bool _loadingText;
    private long? _ownClient;
    private byte[]? _lastAwareness;
    private byte[]? _awarenessPending;
    private long? _lastAwarenessPublish;
    private bool _awarenessTimer;
    private readonly Dictionary<long, (long SeenAt, string? Name)> _peers = new();

    public DocumentEditorViewModel(DocumentsClient documents, AppSession session, DocumentActions actions,
        DocumentSchemaCache schemas, EditorBundleInfo bundle, PendingDocumentUpdates pending, MediaUploader uploader,
        IFilePicker files, IDialogService dialogs, ILauncher launcher, INavigationService navigation,
        DocumentCommentsViewModel comments, DocumentVersionsViewModel versions, Func<PublishDialogViewModel> publish,
        IDispatcher dispatcher, TimeProvider? time = null)
    {
        _documents = documents;
        _session = session;
        _actions = actions;
        _schemas = schemas;
        _bundle = bundle;
        _pending = pending;
        _uploader = uploader;
        _files = files;
        _dialogs = dialogs;
        _launcher = launcher;
        _navigation = navigation;
        _publish = publish;
        _dispatcher = dispatcher;
        _time = time ?? TimeProvider.System;
        _retryDelay = InitialRetryDelay;
        Comments = comments;
        Versions = versions;
        Versions.Restored += async (_, _) => await ReloadContentAsync();
    }

    public DocumentCommentsViewModel Comments { get; }
    public DocumentVersionsViewModel Versions { get; }

    [ObservableProperty] private string _id = "";
    [ObservableProperty] private GetDocumentsIdResponse? _document;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private EditorMode _mode = EditorMode.Loading;
    [ObservableProperty] private string? _modeNotice;
    [ObservableProperty] private SaveStatus _saveStatus = SaveStatus.Saved;
    [ObservableProperty] private string _markdownText = "";
    [ObservableProperty] private string? _readOnlyHtml;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private string? _theirsMarkdown;
    [ObservableProperty] private bool _othersEditing;
    [ObservableProperty] private string? _othersText;
    [ObservableProperty] private bool _remoteChanged;
    [ObservableProperty] private bool _liveAvailable;
    [ObservableProperty] private long _documentBytes;
    [ObservableProperty] private string _selectedText = "";
    [ObservableProperty] private bool _showComments;
    [ObservableProperty] private bool _showVersions;
    [ObservableProperty] private string _theme = "light";

    /// <summary>The role from <c>my_role</c>.</summary>
    public string Role => Document?.MyRole ?? DocumentRoles.Viewer;
    public bool CanEdit => DocumentRoles.CanEdit(Role) && _session.Gate.Can(Actions.EditDocument);
    public bool CanComment => DocumentRoles.CanComment(Role);
    public bool CanManage => DocumentRoles.CanManage(Role);
    public bool IsOwner => Role == DocumentRoles.Owner;
    public bool IsLive => Mode == EditorMode.Live;
    public bool IsMarkdownMode => Mode == EditorMode.Markdown;
    public bool IsReadOnlyMode => Mode == EditorMode.ReadOnly;
    public bool IsPublished => Document?.Blog?.Status is "published" or "scheduled";
    public string PublishButtonText => IsPublished ? "Blog post" : "Publish";
    public bool CanPublish => IsOwner && _session.Gate.Can(Actions.PublishBlog);
    public bool IsDirty => IsMarkdownMode && MarkdownText != _baseMarkdown;
    public string VisibilityLabel => DocumentVisibility.Label(Document?.Visibility);

    /// <summary>The document's watermark as last applied (the <c>/state</c> ETag; not an If-Match value).</summary>
    public string CurrentWatermark { get; private set; } = Watermark.None;

    /// <summary>The <c>version</c> Markdown writes send in <c>If-Match</c>.</summary>
    public long Version => _version;

    /// <summary>Yjs updates the server hasn't stored yet.</summary>
    public int PendingUpdates => _pending.Count(Id);

    /// <summary>Awareness publishes sent (for diagnostics and tests).</summary>
    public int AwarenessPublishes { get; private set; }

    /// <summary>How long the first retry of a failed update waits (doubles up to 30 s).</summary>
    public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Markdown mode saves this long after typing stops; null turns autosave off.</summary>
    public TimeSpan? AutoSaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    public string StatusText => SaveStatus switch
    {
        SaveStatus.Saving => "Saving…",
        SaveStatus.NotSaved => "Not saved",
        _ => "Saved",
    };

    public long SizeLimitBytes => _session.Limits?.Limits?.DocumentMaxBytes is > 0 and var l ? (long)l : 2_000_000;
    public bool IsNearSizeLimit => DocumentBytes >= SizeLimitBytes * 9 / 10;
    public bool IsOverSizeLimit => DocumentBytes > SizeLimitBytes;
    public string? SizeWarning => !IsNearSizeLimit ? null
        : IsOverSizeLimit
            ? $"This document is {FormatBytes(DocumentBytes)}, over the {FormatBytes(SizeLimitBytes)} limit. Remove some content to keep saving."
            : $"This document is {FormatBytes(DocumentBytes)} of the {FormatBytes(SizeLimitBytes)} limit.";

    /// <summary>Raised when the Publish dialog should open.</summary>
    public event EventHandler<PublishDialogViewModel>? PublishRequested;

    // ── Opening ──

    public override Task OnNavigatedToAsync(object? parameter) =>
        parameter is string id ? OpenAsync(id) : Task.CompletedTask;

    public async Task OpenAsync(string documentId)
    {
        Id = documentId;
        Mode = EditorMode.Loading;
        _loadSent = false;
        _state = null;
        Subscribe();

        var ok = await RunAsync(async () =>
        {
            var content = await _documents.GetAsync(documentId);
            ApplyDocument(content);
            var schema = await _schemas.GetAsync();
            var schemaMatches = DocumentSchemaCache.Matches(_bundle.SchemaVersion, schema?.SchemaVersion, content.Document.SchemaVersion);
            var realtime = RealtimeUsable;

            if (schemaMatches && realtime)
            {
                await OpenLiveAsync();
            }
            else if (CanEdit)
            {
                OpenMarkdown(content);
                ModeNotice = !schemaMatches
                    ? DocumentSchemaCache.LossyNotice(schema)
                    : "Live co-editing needs a connection to InterlinedList, so this document opens as Markdown. " +
                      "Saving Markdown can replace what others type at the same time, and drops what Markdown can't hold.";
                if (!schemaMatches) await _dialogs.ShowMessageAsync("Editing as Markdown", ModeNotice);
                // Others' carets still show who's here, when realtime works.
                if (realtime) _tracking ??= _session.Track(Channel);
            }
            else
            {
                Mode = EditorMode.ReadOnly;
                ReadOnlyHtml = Markdig.Markdown.ToHtml(content.Markdown);
                DocumentBytes = Encoding.UTF8.GetByteCount(content.Markdown);
                ModeNotice = schemaMatches ? null : "This version of the app can't show live changes to this document; this is a read-only copy.";
            }
        });
        if (!ok)
        {
            Mode = EditorMode.Unavailable;
            return;
        }

        _ = Comments.LoadAsync(documentId, Role);
        _ = Versions.LoadAsync(documentId, Role);
        Versions.CurrentMarkdown = GetCurrentMarkdownAsync;
    }

    private bool RealtimeUsable => _session.Realtime is not null && _session.RealtimeState is not (RealtimeState.Stopped or RealtimeState.Ended);

    private string Channel => $"doc/{Id}";

    private void ApplyDocument(DocumentContent content)
    {
        Document = content.Document;
        Title = content.Document.Title;
        _version = content.Version;
        OnPropertyChanged(nameof(Role));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanComment));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsOwner));
        OnPropertyChanged(nameof(IsPublished));
        OnPropertyChanged(nameof(PublishButtonText));
        OnPropertyChanged(nameof(CanPublish));
        OnPropertyChanged(nameof(VisibilityLabel));
    }

    private async Task OpenLiveAsync()
    {
        _state = await _documents.GetStateAsync(Id);
        CurrentWatermark = _state.Watermark;
        _tracking ??= _session.Track(Channel);
        Mode = EditorMode.Live;
        await TrySendLoadAsync();
    }

    private void OpenMarkdown(DocumentContent content)
    {
        _loadingText = true;
        MarkdownText = content.Markdown;
        _loadingText = false;
        _baseMarkdown = content.Markdown;
        DocumentBytes = Encoding.UTF8.GetByteCount(content.Markdown);
        Mode = EditorMode.Markdown;
        OnPropertyChanged(nameof(IsDirty));
    }

    partial void OnModeChanged(EditorMode value)
    {
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsMarkdownMode));
        OnPropertyChanged(nameof(IsReadOnlyMode));
    }

    partial void OnSaveStatusChanged(SaveStatus value) => OnPropertyChanged(nameof(StatusText));

    partial void OnDocumentBytesChanged(long value)
    {
        OnPropertyChanged(nameof(IsNearSizeLimit));
        OnPropertyChanged(nameof(IsOverSizeLimit));
        OnPropertyChanged(nameof(SizeWarning));
    }

    // ── Bridge ──

    /// <summary>Connects the editor (the WebView2 page, or a fake in tests).</summary>
    public async Task AttachBridgeAsync(IEditorBridge bridge)
    {
        if (_bridge == bridge) return;
        DetachBridge();
        _bridge = bridge;
        _bridgeReady = bridge.IsReady;
        _loadSent = false;
        bridge.MessageReceived += OnBridgeMessage;
        await TrySendLoadAsync();
    }

    public void DetachBridge()
    {
        if (_bridge is null) return;
        _bridge.MessageReceived -= OnBridgeMessage;
        _bridge = null;
        _bridgeReady = false;
        _loadSent = false;
    }

    private async Task TrySendLoadAsync()
    {
        if (_bridge is null || !_bridgeReady || _state is null || _loadSent || Mode != EditorMode.Live) return;
        _loadSent = true;
        var me = _session.Me;
        await _bridge.SendAsync(new EditorLoad(
            Id,
            Convert.ToBase64String(_state.Update),
            CurrentWatermark,
            CanEdit ? Role : DocumentRoles.CanComment(Role) ? DocumentRoles.Commenter : DocumentRoles.Viewer,
            Theme,
            _session.Me?.Locale ?? System.Globalization.CultureInfo.CurrentUICulture.Name,
            _bundle.SchemaVersion ?? "",
            new EditorUser(me?.DisplayName is { Length: > 0 } n ? n : "@" + (me?.Handle ?? "me"), ColorFor(me?.Id))));
        foreach (var update in _remoteBeforeLoad) await _bridge.SendAsync(new EditorApplyRemoteUpdate(update));
        _remoteBeforeLoad.Clear();
        // Updates held from before (closed while unsent, or offline) go out now.
        if (_pending.Count(Id) > 0) _ = PumpAsync();
    }

    private async void OnBridgeMessage(object? sender, EditorMessage message)
    {
        try
        {
            await HandleBridgeMessageAsync(message);
        }
        catch (Exception e)
        {
            ErrorMessage = ErrorPresenter.Describe(e);
        }
    }

    /// <summary>Handles one message from the editor.</summary>
    public async Task HandleBridgeMessageAsync(EditorMessage message)
    {
        switch (message.Type)
        {
            case "ready":
                _bridgeReady = true;
                _loadSent = false;
                if (!string.IsNullOrEmpty(message.SchemaVersion)) _bundle.SchemaVersion ??= message.SchemaVersion;
                await TrySendLoadAsync();
                break;
            case "loaded":
                _ownClient = message.Client;
                break;
            case "localUpdate" when message.Update is { Length: > 0 } b64:
                if (!CanEdit) break;
                _pending.Add(Id, Convert.FromBase64String(b64));
                OnPropertyChanged(nameof(PendingUpdates));
                await PumpAsync();
                break;
            case "status":
                if (message.Bytes is { } bytes) DocumentBytes = bytes;
                if (message.State == "saving" && SaveStatus == SaveStatus.Saved) SaveStatus = SaveStatus.Saving;
                break;
            case "selectionChanged":
                SelectedText = message.Text ?? "";
                break;
            case "requestImageUpload":
                await InsertImageAsync(message.Data is { Length: > 0 } data
                    ? FileFromBridge(message.Name, message.ContentType, Convert.FromBase64String(data))
                    : null);
                break;
            case "awareness" when message.Update is { Length: > 0 } a && message.Client is { } client:
                OnLocalAwareness(Convert.FromBase64String(a), client);
                break;
            case "commentQuote":
                Comments.StartComment(message.Quote);
                ShowComments = true;
                break;
            case "markdown":
                _markdownRequest?.TrySetResult(message.Text ?? "");
                break;
            case "shortcut" when message.Action == "toggleComments":
                ShowComments = !ShowComments;
                break;
            case "shortcut" when message.Action == "comment":
                await CommentOnSelectionAsync();
                break;
            case "openLink" when Uri.TryCreate(message.Href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto":
                await _launcher.OpenAsync(uri);
                break;
            case "error":
                ErrorMessage = message.Message;
                break;
        }
    }

    // ── Sending local updates ──

    private async Task PumpAsync()
    {
        if (_pumping || string.IsNullOrEmpty(Id)) return;
        _pumping = true;
        var id = Id;
        try
        {
            var needsState = false;
            while (_pending.Peek(id) is { } update)
            {
                SaveStatus = SaveStatus.Saving;
                try
                {
                    var ack = await _documents.PostUpdateAsync(id, update);
                    _pending.Remove(id, update);
                    _retryDelay = InitialRetryDelay;
                    // Someone else's update landed between ours and what we hold, and we
                    // haven't seen its event: re-fetch to be sure we have it.
                    if (Watermark.Compare(ack.PrevWatermark, CurrentWatermark) > 0) needsState = true;
                    CurrentWatermark = Watermark.Max(CurrentWatermark, ack.Watermark);
                }
                catch (ApiException e) when (IsRetryable(e))
                {
                    SaveStatus = SaveStatus.NotSaved;
                    ScheduleRetry();
                    return;
                }
                catch (ApiException e)
                {
                    // The server refused this update (not allowed, too large, not a Yjs update): it can't be stored.
                    _pending.Remove(id, update);
                    ErrorMessage = ErrorPresenter.Describe(e);
                    if (e.Status == HttpStatusCode.Forbidden) await ReopenReadOnlyAsync();
                }
                finally
                {
                    OnPropertyChanged(nameof(PendingUpdates));
                }
            }
            SaveStatus = SaveStatus.Saved;
            if (needsState && id == Id) await RefetchStateAsync();
        }
        finally
        {
            _pumping = false;
        }
    }

    private static bool IsRetryable(ApiException e) =>
        e.Code == ErrorCodes.Network || (int)e.Status == 0 || e.Status == HttpStatusCode.RequestTimeout ||
        e.Status == HttpStatusCode.TooManyRequests || (int)e.Status >= 500 || e.Code == ErrorCodes.IdempotencyInProgress;

    private void ScheduleRetry()
    {
        _retryCts?.Cancel();
        var cts = _retryCts = new CancellationTokenSource();
        var delay = _retryDelay;
        _retryDelay = TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, _retryDelay.Ticks * 2));
        _ = Task.Delay(delay, _time, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _dispatcher.Post(() => _ = PumpAsync());
        }, TaskScheduler.Default);
    }

    /// <summary>Retries now (the page offers "Try again" when an update is waiting).</summary>
    [RelayCommand]
    private Task RetryNowAsync()
    {
        _retryCts?.Cancel();
        _retryDelay = InitialRetryDelay;
        return PumpAsync();
    }

    private async Task ReopenReadOnlyAsync()
    {
        try
        {
            ApplyDocument(await _documents.GetAsync(Id));
            if (_bridge is not null && _state is not null && Mode == EditorMode.Live)
            {
                _loadSent = false;
                _state = await _documents.GetStateAsync(Id);
                CurrentWatermark = _state.Watermark;
                await TrySendLoadAsync();
            }
        }
        catch (ApiException)
        {
        }
    }

    // ── Remote changes ──

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _session.RealtimeEvent += OnRealtimeEvent;
        _session.CatchUp += OnCatchUp;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _session.RealtimeEvent -= OnRealtimeEvent;
        _session.CatchUp -= OnCatchUp;
    }

    private async void OnRealtimeEvent(object? sender, RealtimeEvent e)
    {
        if (e.Channel != Channel) return;
        try
        {
            await HandleRealtimeEventAsync(e);
        }
        catch (Exception ex)
        {
            ErrorMessage = ErrorPresenter.Describe(ex);
        }
    }

    public async Task HandleRealtimeEventAsync(RealtimeEvent e)
    {
        switch (e.Type)
        {
            case "doc.update":
            {
                var update = Str(e.Data, "update");
                var watermark = Str(e.Data, "watermark") ?? Watermark.None;
                var previous = Str(e.Data, "prev_watermark") ?? Watermark.None;
                if (Mode != EditorMode.Live)
                {
                    if (Mode == EditorMode.Markdown && Str(e.Data, "actor") != _session.Me?.Id) RemoteChanged = true;
                    return;
                }
                if (Watermark.Compare(previous, CurrentWatermark) > 0)
                {
                    // We missed an update: the full state has it (and this one).
                    await RefetchStateAsync();
                    return;
                }
                if (update is not null)
                {
                    if (_loadSent && _bridge is not null) await _bridge.SendAsync(new EditorApplyRemoteUpdate(update));
                    else _remoteBeforeLoad.Add(update);
                }
                CurrentWatermark = Watermark.Max(CurrentWatermark, watermark);
                break;
            }
            case "doc.version_created":
                await Versions.RefreshAsync();
                break;
            case "awareness":
                await OnRemoteAwarenessAsync(e.Data);
                break;
        }
    }

    private async void OnCatchUp(object? sender, EventArgs e)
    {
        try
        {
            if (Mode == EditorMode.Live)
            {
                await RefetchStateAsync();
                _retryCts?.Cancel();
                _retryDelay = InitialRetryDelay;
                await PumpAsync();
                _ = Versions.RefreshAsync();
                _ = Comments.RefreshAsync();
            }
            else if (Mode == EditorMode.Markdown && Document is not null)
            {
                var schema = await _schemas.GetAsync();
                LiveAvailable = DocumentSchemaCache.Matches(_bundle.SchemaVersion, schema?.SchemaVersion, Document.SchemaVersion);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ErrorPresenter.Describe(ex);
        }
    }

    /// <summary>Re-fetches <c>/state</c> and applies it (gap, catch-up); held updates go out again after.</summary>
    public async Task RefetchStateAsync()
    {
        if (_refetching)
        {
            _refetchAgain = true;
            return;
        }
        _refetching = true;
        try
        {
            do
            {
                _refetchAgain = false;
                var state = await _documents.GetStateAsync(Id);
                StateFetches++;
                if (_loadSent && _bridge is not null) await _bridge.SendAsync(new EditorApplyRemoteUpdate(Convert.ToBase64String(state.Update)));
                else _state = state;
                CurrentWatermark = Watermark.Max(CurrentWatermark, state.Watermark);
            } while (_refetchAgain);
        }
        catch (ApiException ex)
        {
            ErrorMessage = ErrorPresenter.Describe(ex);
        }
        finally
        {
            _refetching = false;
        }
        // Re-sending Yjs updates is safe; the server keeps what it lacks.
        if (_pending.Count(Id) > 0) _ = PumpAsync();
    }

    /// <summary><c>/state</c> re-fetches after opening (gaps, catch-up, restores).</summary>
    public int StateFetches { get; private set; }

    private async Task ReloadContentAsync()
    {
        try
        {
            if (Mode == EditorMode.Live) await RefetchStateAsync();
            var content = await _documents.GetAsync(Id);
            ApplyDocument(content);
            if (Mode == EditorMode.Markdown) OpenMarkdown(content);
            else if (Mode == EditorMode.ReadOnly) ReadOnlyHtml = Markdig.Markdown.ToHtml(content.Markdown);
        }
        catch (ApiException e)
        {
            ErrorMessage = ErrorPresenter.Describe(e);
        }
    }

    // ── Awareness ──

    private void OnLocalAwareness(byte[] update, long client)
    {
        _ownClient = client;
        _lastAwareness = update;
        bool publishNow;
        lock (_awarenessGate)
        {
            _awarenessPending = update;
            var elapsed = _lastAwarenessPublish is { } last ? _time.GetElapsedTime(last) : TimeSpan.MaxValue;
            publishNow = elapsed >= AwarenessInterval;
            if (!publishNow && !_awarenessTimer)
            {
                _awarenessTimer = true;
                var wait = AwarenessInterval - elapsed;
                _ = Task.Delay(wait, _time).ContinueWith(_ =>
                {
                    lock (_awarenessGate) _awarenessTimer = false;
                    PublishAwareness();
                }, TaskScheduler.Default);
            }
        }
        if (publishNow) PublishAwareness();
    }

    private void PublishAwareness()
    {
        byte[]? update;
        lock (_awarenessGate)
        {
            update = _awarenessPending;
            _awarenessPending = null;
            if (update is null) return;
            _lastAwarenessPublish = _time.GetTimestamp();
            AwarenessPublishes++;
        }
        PublishAwarenessUpdate(update);
    }

    private void PublishAwarenessUpdate(byte[] update)
    {
        if (_ownClient is not { } client || _session.Realtime is not { } realtime) return;
        // Lossy: refused or offline publishes are dropped (spec §5.4).
        _ = realtime.PublishAsync($"{Channel}/awareness", new
        {
            type = "awareness",
            data = new { update = Convert.ToBase64String(update), client },
        });
    }

    private async Task OnRemoteAwarenessAsync(JsonElement data)
    {
        var update = Str(data, "update");
        if (update is null || !data.TryGetProperty("client", out var c) || !c.TryGetInt64(out var client)) return;
        if (client == _ownClient) return; // our own echo

        try
        {
            foreach (var (peer, _, state) in AwarenessCodec.Decode(Convert.FromBase64String(update)))
            {
                if (peer == _ownClient) continue;
                if (AwarenessCodec.IsRemoval(state)) _peers.Remove(peer);
                else _peers[peer] = (_time.GetTimestamp(), AwarenessCodec.UserName(state));
            }
        }
        catch (Exception)
        {
            // Not a well-formed awareness update; still forward it to the editor to judge.
        }
        // Peers that went quiet for 30 s have left (y-protocols' timeout).
        foreach (var stale in _peers.Where(p => _time.GetElapsedTime(p.Value.SeenAt) > TimeSpan.FromSeconds(30)).Select(p => p.Key).ToList())
            _peers.Remove(stale);
        OthersEditing = _peers.Count > 0;
        var names = _peers.Values.Select(p => p.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        OthersText = !OthersEditing ? null
            : names.Count == 0 ? "Someone else has this document open."
            : $"{string.Join(", ", names)} {(names.Count == 1 ? "has" : "have")} this document open.";

        if (Mode == EditorMode.Live && _loadSent && _bridge is not null) await _bridge.SendAsync(new EditorApplyAwareness(update));
    }

    // ── Markdown mode ──

    partial void OnMarkdownTextChanged(string value)
    {
        if (_loadingText || Mode != EditorMode.Markdown) return;
        DocumentBytes = Encoding.UTF8.GetByteCount(value);
        OnPropertyChanged(nameof(IsDirty));
        if (IsDirty && SaveStatus == SaveStatus.Saved) SaveStatus = SaveStatus.NotSaved;
        _autoSaveCts?.Cancel();
        if (AutoSaveDelay is not { } delay) return;
        var cts = _autoSaveCts = new CancellationTokenSource();
        _ = Task.Delay(delay, _time, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _dispatcher.Post(() => _ = SaveCommand.ExecuteAsync(null));
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Saves Markdown: re-reads the document right before writing (live edits don't change the
    /// version), merges what others changed, then <c>PUT …/content</c> with <c>If-Match</c>.
    /// </summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Mode != EditorMode.Markdown || !IsDirty || HasConflict) return;
        if (IsOverSizeLimit)
        {
            ErrorMessage = SizeWarning;
            SaveStatus = SaveStatus.NotSaved;
            return;
        }
        SaveStatus = SaveStatus.Saving;
        var ok = await RunAsync(async () =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var mine = MarkdownText;
                var current = await _documents.GetAsync(Id);
                var text = mine;
                if (current.Markdown != _baseMarkdown)
                {
                    var merged = MarkdownMerge.Merge(_baseMarkdown, mine, current.Markdown);
                    if (merged is null)
                    {
                        ShowConflict(current);
                        return;
                    }
                    text = merged;
                }
                try
                {
                    var written = await _documents.PutContentAsync(Id, text, current.Version);
                    _version = written.Version;
                    _baseMarkdown = text;
                    if (MarkdownText == mine && text != mine)
                    {
                        _loadingText = true;
                        MarkdownText = text;
                        _loadingText = false;
                    }
                    RemoteChanged = false;
                    OnPropertyChanged(nameof(IsDirty));
                    SaveStatus = IsDirty ? SaveStatus.NotSaved : SaveStatus.Saved;
                    if (text != mine) StatusMessage = "Merged with changes someone else made.";
                    return;
                }
                catch (ApiException e) when (e.Is(ErrorCodes.VersionConflict) || e.Is(ErrorCodes.PreconditionRequired))
                {
                    // Changed between our read and write: read again and merge once more.
                }
            }
            ShowConflict(await _documents.GetAsync(Id));
        }, showBusy: false);
        if (!ok) SaveStatus = SaveStatus.NotSaved;
    }

    private void ShowConflict(DocumentContent current)
    {
        HasConflict = true;
        TheirsMarkdown = current.Markdown;
        _version = current.Version;
        SaveStatus = SaveStatus.NotSaved;
        StatusMessage = "Someone else changed the same part of this document. Keep your version or use theirs.";
    }

    /// <summary>Resolves a conflict by writing my text over theirs (with their latest version in If-Match).</summary>
    [RelayCommand]
    private async Task KeepMineAsync()
    {
        if (!HasConflict) return;
        var ok = await RunAsync(async () =>
        {
            var current = await _documents.GetAsync(Id);
            var written = await _documents.PutContentAsync(Id, MarkdownText, current.Version);
            _version = written.Version;
            _baseMarkdown = MarkdownText;
            HasConflict = false;
            TheirsMarkdown = null;
            SaveStatus = SaveStatus.Saved;
            OnPropertyChanged(nameof(IsDirty));
        });
        if (!ok) SaveStatus = SaveStatus.NotSaved;
    }

    /// <summary>Resolves a conflict by taking the server's text (mine is discarded).</summary>
    [RelayCommand]
    private async Task UseTheirsAsync()
    {
        if (!HasConflict) return;
        await RunAsync(async () =>
        {
            var current = await _documents.GetAsync(Id);
            ApplyDocument(current);
            OpenMarkdown(current);
            HasConflict = false;
            TheirsMarkdown = null;
            SaveStatus = SaveStatus.Saved;
        });
    }

    /// <summary>Back to live co-editing once realtime returns (when nothing is unsaved).</summary>
    [RelayCommand]
    private async Task SwitchToLiveAsync()
    {
        if (!LiveAvailable || Mode != EditorMode.Markdown) return;
        if (IsDirty) await SaveAsync();
        if (IsDirty || HasConflict) return;
        LiveAvailable = false;
        ModeNotice = null;
        await RunAsync(OpenLiveAsync);
    }

    // ── Commands ──

    /// <summary>Runs a toolbar command in the editor (the CommandBar mirror).</summary>
    [RelayCommand]
    private async Task ExecAsync(string? command)
    {
        if (string.IsNullOrEmpty(command) || _bridge is null || Mode != EditorMode.Live) return;
        if (command == "link")
        {
            var href = await _dialogs.PromptAsync("Link", "Link address (leave empty to remove the link)", "https://");
            if (href is null) return;
            await _bridge.SendAsync(new EditorExec("link", new Dictionary<string, object?> { ["href"] = href }));
            return;
        }
        if (command == "insertImage")
        {
            await InsertImageAsync(null);
            return;
        }
        await _bridge.SendAsync(new EditorExec(command));
    }

    [RelayCommand]
    private void ToggleComments() => ShowComments = !ShowComments;

    [RelayCommand]
    private void ToggleVersions() => ShowVersions = !ShowVersions;

    /// <summary>Comment on the selection: <c>anchor {quote}</c> from the editor's selection.</summary>
    [RelayCommand]
    private async Task CommentOnSelectionAsync(string? markdownSelection = null)
    {
        if (!CanComment) return;
        var quote = Mode == EditorMode.Live ? SelectedText : markdownSelection ?? "";
        if (Mode == EditorMode.Live && quote.Length == 0 && _bridge is not null)
        {
            await _bridge.SendAsync(new EditorGetSelection()); // answered with commentQuote
            return;
        }
        Comments.StartComment(quote);
        ShowComments = true;
    }

    /// <summary>Insert image: file picker (or the pasted/dropped file) → upload (purpose document) → image node.</summary>
    public async Task InsertImageAsync(PickedFile? file)
    {
        if (!CanEdit) return;
        if (file is null)
        {
            var picked = await _files.PickFilesAsync([".jpg", ".jpeg", ".png", ".gif", ".webp"], multiple: false);
            if (picked.Count == 0) return;
            file = picked[0];
        }
        if (MediaUploader.KindFor(file.ContentType) != "image")
        {
            ErrorMessage = "Only images can be inserted into a document.";
            return;
        }
        if (_uploader.Validate(file) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }
        await RunAsync(async () =>
        {
            StatusMessage = $"Uploading {file.Name}…";
            var media = await _uploader.UploadAsync(file, "document");
            if (media.Status != "ready" || media.Url is null)
            {
                ErrorMessage = "The image couldn't be processed. Try another one.";
                return;
            }
            var alt = await _dialogs.PromptAsync("Describe the image", "Alt text helps people who can't see it.", Path.GetFileNameWithoutExtension(file.Name)) ?? "";
            StatusMessage = null;
            if (Mode == EditorMode.Live && _bridge is not null)
                await _bridge.SendAsync(new EditorInsertImage(media.Url, alt));
            else if (Mode == EditorMode.Markdown)
                MarkdownText = MarkdownText.TrimEnd('\n') + $"\n\n![{alt.Replace("]", "\\]")}]({media.Url})\n";
        }, showBusy: false);
    }

    private static PickedFile FileFromBridge(string? name, string? contentType, byte[] data) =>
        new(name is { Length: > 0 } n ? n : "pasted-image.png", contentType ?? MediaUploader.ContentTypeFor(name ?? ".png"), data.Length,
            () => new MemoryStream(data));

    [RelayCommand]
    private async Task RenameAsync()
    {
        var title = Title.Trim();
        if (Document is null || title.Length == 0 || title == Document.Title || !CanEdit) return;
        if (title.Length > NewDocumentViewModel.MaxTitleLength)
        {
            ErrorMessage = $"Titles can be up to {NewDocumentViewModel.MaxTitleLength} characters.";
            return;
        }
        await RunAsync(async () =>
        {
            var meta = await _documents.RenameAsync(Id, title);
            Document.Title = meta.Title;
            Title = meta.Title;
        });
    }

    public Task<bool> SetVisibilityAsync(string visibility) => RunAsync(async () =>
    {
        if (Document is null) return;
        var meta = await _documents.SetVisibilityAsync(Id, visibility);
        Document.Visibility = meta.Visibility;
        OnPropertyChanged(nameof(VisibilityLabel));
    });

    [RelayCommand]
    private Task ShareAsync() => Document is null ? Task.CompletedTask : _actions.ShareDocumentAsync(Id, Title);

    [RelayCommand]
    private Task ExportAsync(string? format) => RunAsync(async () =>
    {
        format ??= ExportFormats.Markdown;
        if (format == ExportFormats.Pdf) StatusMessage = "Preparing a PDF…";
        StatusMessage = await _actions.ExportDocumentAsync(Id, Title, format) ?? StatusMessage;
    });

    [RelayCommand]
    private void CreateFrom()
    {
        if (SelectedText.Length > 0) _actions.CreateFromSelection(SelectedText, Id);
        else _actions.CreateFromDocument(Id, Title);
    }

    [RelayCommand]
    private async Task PublishAsync()
    {
        if (!IsOwner) return;
        var vm = _publish();
        await vm.LoadAsync(Id);
        vm.Completed += async (_, _) => await ReloadMetadataAsync();
        PublishRequested?.Invoke(this, vm);
    }

    private async Task ReloadMetadataAsync()
    {
        try
        {
            var content = await _documents.GetAsync(Id);
            ApplyDocument(content);
        }
        catch (ApiException e)
        {
            ErrorMessage = ErrorPresenter.Describe(e);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!IsOwner) return;
        if (!await _dialogs.ConfirmAsync("Move to Trash?", $"“{Title}” moves to Trash. You can restore it from there.", "Move to Trash", "Cancel", destructive: true))
            return;
        if (await RunAsync(() => _documents.DeleteAsync(Id)))
        {
            _ = _session.RefreshCapabilitiesAsync();
            _navigation.NavigateTo(Pages.Documents);
        }
    }

    partial void OnThemeChanged(string value)
    {
        if (_bridge is not null && _loadSent) _ = _bridge.SendAsync(new EditorSetTheme(value));
    }

    /// <summary>The current Markdown: from the editor in Live mode, otherwise the text or the API.</summary>
    public async Task<string> GetCurrentMarkdownAsync()
    {
        if (Mode == EditorMode.Markdown) return MarkdownText;
        if (Mode == EditorMode.Live && _bridge is not null && _loadSent)
        {
            var tcs = _markdownRequest = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            await _bridge.SendAsync(new EditorGetMarkdown());
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(3), _time));
            if (done == tcs.Task) return await tcs.Task;
        }
        return (await _documents.GetAsync(Id)).Markdown;
    }

    // ── Closing ──

    public override void OnNavigatedFrom()
    {
        Unsubscribe();
        _autoSaveCts?.Cancel();
        _retryCts?.Cancel();
        if (Mode == EditorMode.Markdown && IsDirty && !HasConflict) _ = SaveAsync();

        // Remove our caret for others right away (the editor does too, when it can).
        if (_ownClient is { } client && _lastAwareness is { } last)
        {
            var clock = AwarenessCodec.Decode(last).Where(e => e.Client == client).Select(e => e.Clock).DefaultIfEmpty(0).Max();
            lock (_awarenessGate) _awarenessPending = null;
            PublishAwarenessUpdate(AwarenessCodec.EncodeRemoval(client, clock + 1));
        }
        if (_bridge is not null && _loadSent) _ = _bridge.SendAsync(new EditorClose());
        DetachBridge();
        _tracking?.Dispose();
        _tracking = null;
        _peers.Clear();
        // Unsent updates stay in PendingDocumentUpdates and go out when the document opens again.
    }

    // ── Helpers ──

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string ColorFor(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return CaretColors[0];
        var hash = 0;
        foreach (var c in userId) hash = unchecked(hash * 31 + c);
        return CaretColors[(int)((uint)hash % CaretColors.Length)];
    }

    private static string FormatBytes(long bytes) => bytes >= 1_000_000
        ? $"{bytes / 1_000_000d:0.#} MB"
        : $"{Math.Max(1, bytes / 1000)} KB";
}
