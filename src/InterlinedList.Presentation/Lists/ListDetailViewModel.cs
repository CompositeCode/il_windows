using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Links;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Lists;

/// <summary>A table column: a visible field with its width.</summary>
public sealed partial class ColumnViewModel : ObservableObject
{
    public required Field Field { get; init; }
    public string Key => Field.Key;
    public string Label => Field.Label;
    public string Type => Field.Type;
    [ObservableProperty] private double _width = 160;
}

/// <summary>
/// A list (spec §8.4–8.9): fields, views, rows with numbered and keyset paging, one sort key,
/// filters and search, inline editing with field-level conflict resolution, paste, import,
/// realtime updates, presence and the More list actions.
/// </summary>
public sealed partial class ListDetailViewModel : ViewModelBase
{
    public const int NumberedLimit = RowsQuery.MaxOffset;

    private readonly ListsClient _lists;
    private readonly JobsClient _jobs;
    private readonly MediaClient _media;
    private readonly MediaUploader _uploader;
    private readonly GitHubClient _github;
    private readonly AppSession _session;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IClipboard _clipboard;
    private readonly IFilePicker _files;
    private readonly ILauncher _launcher;
    private readonly INotifier _notifier;
    private readonly IShareDialogService _share;
    private readonly IDispatcher _dispatcher;
    private readonly TimeProvider _time;

    private IDisposable? _tracking;
    private ListPresence? _presence;
    private string? _nextCursor;
    private readonly Stack<string?> _keysetBack = new();
    private string? _keysetCursor;
    private string? _pendingRowId;

    public ListDetailViewModel(ListsClient lists, JobsClient jobs, MediaClient media, MediaUploader uploader, GitHubClient github,
        AppSession session, INavigationService navigation, IDialogService dialogs, IClipboard clipboard, IFilePicker files,
        ILauncher launcher, INotifier notifier, IShareDialogService share, IDispatcher dispatcher, TimeProvider? time = null)
    {
        _lists = lists;
        _jobs = jobs;
        _media = media;
        _uploader = uploader;
        _github = github;
        _session = session;
        _navigation = navigation;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _files = files;
        _launcher = launcher;
        _notifier = notifier;
        _share = share;
        _dispatcher = dispatcher;
        _time = time ?? TimeProvider.System;
        FilterBuilder = new RuleGroupBuilderViewModel();
    }

    internal ListsClient Lists => _lists;
    internal MediaClient Media => _media;
    internal IDispatcher Dispatcher => _dispatcher;

    // ── List ──

    public string ListId { get; private set; } = "";

    [ObservableProperty] private List? _list;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private long _schemaVersion;
    [ObservableProperty] private bool _watching;

    public string? MyRole => List?.MyRole;
    public bool CanEdit => ListsAccess.CanEdit(MyRole) && _session.Gate.Can(Core.Gating.Actions.EditList);
    public bool CanComment => ListsAccess.Rank(MyRole) >= ListsAccess.Rank("commenter");
    public bool CanManage => ListsAccess.CanManage(MyRole);
    public bool IsOwner => MyRole == "owner";
    public bool IsGitHub => List?.Source == "github";
    public bool IsPublic => List?.Visibility == "public";
    public string? PublicUrl => IsPublic && List is { } l ? new Uri(new Uri("https://interlinedlist.com"), l.Route).ToString() : null;
    public string RssUrl => _lists.RssUrl(ListId).ToString();

    public ObservableCollection<ListBreadcrumbsItem> Breadcrumbs { get; } = new();
    public ObservableCollection<ListContributor> Contributors { get; } = new();
    [ObservableProperty] private long _contributorCount;

    partial void OnListChanged(List? value)
    {
        Title = value?.Title ?? "";
        foreach (var name in new[] { nameof(MyRole), nameof(CanEdit), nameof(CanComment), nameof(CanManage), nameof(IsOwner), nameof(IsGitHub), nameof(IsPublic), nameof(PublicUrl) })
            OnPropertyChanged(name);
    }

    // ── Fields and columns ──

    public ObservableCollection<Field> Fields { get; } = new();
    public ObservableCollection<ColumnViewModel> Columns { get; } = new();

    // ── Rows and paging ──

    public ObservableCollection<RowViewModel> Rows { get; } = new();

    [ObservableProperty] private int _pageSize = 50;
    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private long? _totalCount;
    [ObservableProperty] private bool _isKeysetMode;
    [ObservableProperty] private bool _hasMore;

    /// <summary>"123 rows", or "10,000+ rows" at the API's cap.</summary>
    public string TotalText => TotalCount is { } t ? (t >= NumberedLimit ? "10,000+ rows" : $"{t:N0} rows") : "";
    public int PageCount => TotalCount is { } t ? (int)Math.Max(1, Math.Ceiling(Math.Min(t, NumberedLimit) / (double)PageSize)) : PageIndex + 1;
    public string PageText => IsKeysetMode ? $"Page {PageIndex + 1}" : $"Page {PageIndex + 1} of {PageCount}{(TotalCount >= NumberedLimit ? "+" : "")}";
    public bool CanGoPrevious => PageIndex > 0;
    public bool CanGoNext => HasMore;

    partial void OnTotalCountChanged(long? value) => NotifyPaging();
    partial void OnPageIndexChanged(int value) => NotifyPaging();
    partial void OnHasMoreChanged(bool value) => NotifyPaging();
    partial void OnIsKeysetModeChanged(bool value) => NotifyPaging();

    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    // ── Sort, filter, search ──

    /// <summary>One sort key: a field key, <c>position</c>, <c>created_at</c> or <c>updated_at</c>; null = the view's.</summary>
    [ObservableProperty] private string? _sortField;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private bool _hasFilter;

    public RuleGroupBuilderViewModel FilterBuilder { get; }

    public string FilterSummary => HasFilter ? FilterBuilder.Summary : "No filter";

    private RuleGroupNode? _appliedFilter;

    /// <summary>The ad-hoc filter (the view's filter is applied by the server via <c>view_id</c>).</summary>
    public RuleGroupNode? AppliedFilter => _appliedFilter;

    // ── Views ──

    public ObservableCollection<View> SharedViews { get; } = new();
    public ObservableCollection<View> PersonalViews { get; } = new();
    [ObservableProperty] private View? _currentView;
    [ObservableProperty] private ViewPrefs _prefs = new();

    public string ViewKind => CurrentView?.Kind ?? "table";
    public bool IsTableView => ViewKind == "table";
    public bool IsKanbanView => ViewKind == "kanban";
    public bool IsCalendarView => ViewKind == "calendar";
    public bool IsGalleryView => ViewKind == "gallery";
    public bool IsTreeView => ViewKind == "tree";

    [ObservableProperty] private KanbanViewModel? _kanban;
    [ObservableProperty] private CalendarViewModel? _calendar;
    [ObservableProperty] private GalleryViewModel? _gallery;
    [ObservableProperty] private TreeViewModel? _tree;

    partial void OnCurrentViewChanged(View? value)
    {
        foreach (var name in new[] { nameof(ViewKind), nameof(IsTableView), nameof(IsKanbanView), nameof(IsCalendarView), nameof(IsGalleryView), nameof(IsTreeView), nameof(CanEditCurrentView) })
            OnPropertyChanged(name);
    }

    public bool CanEditCurrentView => CurrentView is { } v && (v.Scope == "personal" || CanManage);

    // ── Navigation ──

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        string? listId = null;
        switch (parameter)
        {
            case string s: listId = s; break;
            case List l: listId = l.Id; break;
            case AppRoute.ListById r: listId = r.ListId; _pendingRowId = r.RowId; break;
            case AppRoute.ListBySlug r:
                await RunAsync(async () => listId = (await _lists.GetListBySlugAsync(r.Handle, r.Slug)).Id);
                break;
        }
        if (listId is null) return;
        await OpenAsync(listId);
    }

    public override void OnNavigatedFrom() => _ = CloseAsync();

    /// <summary>Opens a list: metadata, fields, views, the first page of rows, realtime and presence.</summary>
    public async Task<bool> OpenAsync(string listId)
    {
        await CloseAsync();
        ListId = listId;
        var ok = await RunAsync(async () =>
        {
            var list = await _lists.GetListAsync(listId);
            ApplyList(list);
            await LoadViewsAsync(selectInitial: true);
            await LoadRowsAsync();
        });
        if (!ok) return false;

        _session.RealtimeEvent += OnRealtimeEvent;
        _session.CatchUp += OnCatchUp;
        _tracking = _session.Track("list/" + listId);
        _presence = new ListPresence(_session, _dispatcher, listId, _time);
        _presence.PeersChanged += (_, _) => UpdateViewers();
        _ = StartPresenceWhenReadyAsync(_presence);
        _ = LoadContributorsAsync();

        if (_pendingRowId is { } rowId)
        {
            _pendingRowId = null;
            await OpenRowDetailsByIdAsync(rowId);
        }
        return true;
    }

    public async Task CloseAsync()
    {
        _session.RealtimeEvent -= OnRealtimeEvent;
        _session.CatchUp -= OnCatchUp;
        _tracking?.Dispose();
        _tracking = null;
        if (_presence is { } p)
        {
            _presence = null;
            await p.LeaveAsync();
            p.Dispose();
        }
    }

    private void ApplyList(List list)
    {
        List = list;
        SchemaVersion = list.SchemaVersion;
        Watching = list.Watching ?? false;
        Breadcrumbs.Clear();
        foreach (var b in list.Breadcrumbs ?? []) Breadcrumbs.Add(b);
        if (list.Fields is { } fields) ApplyFields(fields);
    }

    private void ApplyFields(IEnumerable<Field> fields)
    {
        var active = fields.Where(f => f.ArchivedAt is null).OrderBy(f => f.DisplayOrder).ToList();
        Fields.Clear();
        foreach (var f in active) Fields.Add(f);
        FilterBuilder.SetFields(active);
        RebuildColumns();
        RebuildRows();
    }

    /// <summary>Visible fields in column order: the view's column order and hidden columns; hidden fields stay out of default views.</summary>
    private void RebuildColumns()
    {
        var config = CurrentView?.Config;
        var hidden = config?.HiddenColumns?.ToHashSet() ?? Fields.Where(f => f.Hidden).Select(f => f.Key).ToHashSet();
        var order = config?.ColumnOrder ?? [];
        var visible = Fields.Where(f => !hidden.Contains(f.Key))
            .OrderBy(f => order.IndexOf(f.Key) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(f => f.DisplayOrder)
            .ToList();
        Columns.Clear();
        foreach (var f in visible)
            Columns.Add(new ColumnViewModel
            {
                Field = f,
                Width = config?.ColumnWidths is { } w && w.TryGetValue(f.Key, out var px) ? Math.Clamp(px, 40, 2000) : DefaultWidth(f.Type),
            });
    }

    private static double DefaultWidth(string type) => type switch
    {
        FieldTypes.Boolean or FieldTypes.Rating => 100,
        FieldTypes.Textarea or FieldTypes.Markdown => 260,
        FieldTypes.Number or FieldTypes.Currency or FieldTypes.Duration => 120,
        _ => 160,
    };

    internal IReadOnlyList<Field> ColumnFields() => Columns.Count > 0 ? Columns.Select(c => c.Field).ToList() : Fields.ToList();

    public async Task ReloadFieldsAsync()
    {
        var result = await _lists.GetFieldsAsync(ListId);
        SchemaVersion = result.SchemaVersion;
        ApplyFields(result.Data);
    }

    // ── Rows ──

    internal RowsQuery BaseQuery() => new()
    {
        Limit = PageSize,
        ViewId = CurrentView?.Id,
        Filter = _appliedFilter,
        SortField = SortField,
        SortDescending = SortDescending,
        Q = SearchText,
    };

    /// <summary>Loads the current page: numbered (offset + total) up to 10,000 rows, keyset after that.</summary>
    public async Task LoadRowsAsync()
    {
        // Realtime refreshes, catch-up and paging can overlap: one load at a time.
        await _rowsGate.WaitAsync();
        try { await LoadRowsCoreAsync(); }
        finally { _rowsGate.Release(); }
    }

    private readonly SemaphoreSlim _rowsGate = new(1, 1);

    private async Task LoadRowsCoreAsync()
    {
        Page<ListRow> page;
        if (IsKeysetMode)
        {
            page = await _lists.GetRowsAsync(ListId, BaseQuery() with { Cursor = _keysetCursor });
        }
        else
        {
            page = await _lists.GetRowsAsync(ListId, BaseQuery() with { Offset = PageIndex * PageSize, IncludeTotal = true });
            TotalCount = page.PageInfo.Total;
        }
        _nextCursor = page.PageInfo.NextCursor;
        HasMore = page.PageInfo.HasMore;
        ReplaceRows(page.Data);
        await RefreshKindViewAsync();
    }

    private void ReplaceRows(IEnumerable<ListRow> rows)
    {
        var fields = ColumnFields();
        Rows.Clear();
        foreach (var r in rows) Rows.Add(ApplyWidths(new RowViewModel(r, fields)));
        UpdateViewers();
    }

    /// <summary>Gives each cell its column's width.</summary>
    internal RowViewModel ApplyWidths(RowViewModel row)
    {
        foreach (var cell in row.Cells)
            if (Columns.FirstOrDefault(c => c.Key == cell.Key) is { } column) cell.Width = column.Width;
        return row;
    }

    private void RebuildRows()
    {
        var fields = ColumnFields();
        foreach (var row in Rows)
        {
            row.Rebuild(fields);
            ApplyWidths(row);
        }
    }

    [RelayCommand]
    public Task<bool> RefreshAsync() => RunAsync(async () =>
    {
        var list = await _lists.GetListAsync(ListId);
        ApplyList(list);
        await LoadViewsAsync(selectInitial: false);
        await LoadRowsAsync();
    });

    /// <summary>Re-reads the rows on screen without a busy indicator (realtime, catch-up).</summary>
    internal Task RefreshRowsQuietlyAsync() => RunAsync(LoadRowsAsync, showBusy: false);

    [RelayCommand]
    public Task<bool> NextPageAsync() => RunAsync(async () =>
    {
        if (!HasMore) return;
        var nextOffset = (PageIndex + 1) * PageSize;
        if (!IsKeysetMode && nextOffset + PageSize > NumberedLimit)
        {
            // Numbered pages stop at the 10,000-row cap: continue with the cursor (G41).
            IsKeysetMode = true;
            _keysetBack.Clear();
            _keysetBack.Push(null);
            _keysetCursor = _nextCursor;
        }
        else if (IsKeysetMode)
        {
            _keysetBack.Push(_keysetCursor);
            _keysetCursor = _nextCursor;
        }
        PageIndex++;
        await LoadRowsAsync();
    });

    [RelayCommand]
    public Task<bool> PreviousPageAsync() => RunAsync(async () =>
    {
        if (PageIndex == 0) return;
        PageIndex--;
        if (IsKeysetMode)
        {
            var previous = _keysetBack.Count > 0 ? _keysetBack.Pop() : null;
            if (previous is null)
            {
                // Back to the last numbered page.
                IsKeysetMode = false;
                _keysetCursor = null;
            }
            else _keysetCursor = previous;
        }
        await LoadRowsAsync();
    });

    /// <summary>Jumps to a numbered page (within the first 10,000 rows).</summary>
    public Task<bool> GoToPageAsync(int pageIndex) => RunAsync(async () =>
    {
        var max = Math.Max(0, (NumberedLimit - PageSize) / PageSize);
        PageIndex = Math.Clamp(pageIndex, 0, Math.Min(max, PageCount - 1));
        IsKeysetMode = false;
        _keysetCursor = null;
        await LoadRowsAsync();
    });

    /// <summary>Appends the next page (infinite scroll in the virtualised table).</summary>
    [RelayCommand]
    public Task<bool> LoadMoreAsync() => RunAsync(async () =>
    {
        if (!HasMore || _nextCursor is null) return;
        var page = await _lists.GetRowsAsync(ListId, BaseQuery() with { Cursor = _nextCursor });
        _nextCursor = page.PageInfo.NextCursor;
        HasMore = page.PageInfo.HasMore;
        var fields = ColumnFields();
        foreach (var r in page.Data.Where(r => Rows.All(x => x.Id != r.Id))) Rows.Add(ApplyWidths(new RowViewModel(r, fields)));
    }, showBusy: false);

    private Task<bool> ReloadFromFirstPageAsync() => RunAsync(async () =>
    {
        PageIndex = 0;
        IsKeysetMode = false;
        _keysetCursor = null;
        await LoadRowsAsync();
    });

    /// <summary>Sorts by one key (the API supports a single sort key).</summary>
    public Task<bool> SortByAsync(string? field, bool descending = false)
    {
        SortField = field;
        SortDescending = descending;
        return ReloadFromFirstPageAsync();
    }

    [RelayCommand]
    public Task<bool> ToggleSortAsync(ColumnViewModel column) =>
        SortByAsync(column.Key, SortField == column.Key && !SortDescending);

    [RelayCommand]
    public Task<bool> SearchAsync() => ReloadFromFirstPageAsync();

    /// <summary>Applies the filter built in <see cref="FilterBuilder"/>.</summary>
    [RelayCommand]
    public async Task<bool> ApplyFilterAsync()
    {
        if (FilterBuilder.Validate() is { } error) { ErrorMessage = error; return false; }
        _appliedFilter = FilterBuilder.Build();
        HasFilter = _appliedFilter is not null;
        OnPropertyChanged(nameof(FilterSummary));
        return await ReloadFromFirstPageAsync();
    }

    [RelayCommand]
    public Task<bool> ClearFilterAsync()
    {
        FilterBuilder.Clear();
        _appliedFilter = null;
        HasFilter = false;
        OnPropertyChanged(nameof(FilterSummary));
        return ReloadFromFirstPageAsync();
    }

    // ── Views ──

    private async Task LoadViewsAsync(bool selectInitial)
    {
        var views = await _lists.GetViewsAsync(ListId);
        Prefs = views.Prefs;
        SharedViews.Clear();
        PersonalViews.Clear();
        foreach (var v in views.Data.OrderBy(v => v.Position))
            (v.Scope == "shared" ? SharedViews : PersonalViews).Add(v);
        var all = SharedViews.Concat(PersonalViews).ToList();
        View? pick;
        if (selectInitial || CurrentView is null)
            pick = all.FirstOrDefault(v => v.Id == Prefs.DefaultViewId) ?? all.FirstOrDefault(v => v.IsDefault) ?? all.FirstOrDefault();
        else
            pick = all.FirstOrDefault(v => v.Id == CurrentView.Id) ?? all.FirstOrDefault(v => v.IsDefault) ?? all.FirstOrDefault();
        ApplyView(pick);
    }

    private void ApplyView(View? view)
    {
        CurrentView = view;
        var sort = view?.Config.Sort?.FirstOrDefault();
        SortField = null;
        SortDescending = false;
        if (sort is not null) { SortField = sort.Field; SortDescending = sort.Direction == "desc"; }
        RebuildColumns();
        RebuildRows();
        Kanban = view?.Kind == "kanban" ? new KanbanViewModel(this) : null;
        Calendar = view?.Kind == "calendar" ? new CalendarViewModel(this, _time) : null;
        Gallery = view?.Kind == "gallery" ? new GalleryViewModel(this) : null;
        Tree = view?.Kind == "tree" ? new TreeViewModel(this) : null;
    }

    private async Task RefreshKindViewAsync()
    {
        if (Kanban is { } k) await k.LoadAsync();
        if (Calendar is { } c) await c.LoadAsync();
        if (Gallery is { } g) await g.LoadAsync();
        if (Tree is { } t) await t.LoadAsync();
    }

    /// <summary>Switches view: the view's filter and first sort key apply on the server (<c>view_id</c>).</summary>
    [RelayCommand]
    public Task<bool> SelectViewAsync(View view) => RunAsync(async () =>
    {
        ApplyView(view);
        PageIndex = 0;
        IsKeysetMode = false;
        await LoadRowsAsync();
        try { await _lists.SetViewPrefsAsync(ListId, view.Id, null); }
        catch (ApiException) { /* best effort */ }
    });

    private async Task LoadContributorsAsync()
    {
        try
        {
            var result = await _lists.GetContributorsAsync(ListId);
            _dispatcher.Post(() =>
            {
                Contributors.Clear();
                foreach (var c in result.Data) Contributors.Add(c);
                ContributorCount = result.Total;
            });
        }
        catch (ApiException) { }
    }

    public Task ReloadContributorsAsync() => LoadContributorsAsync();

    internal RowViewModel? FindRow(string rowId) => Rows.FirstOrDefault(r => r.Id == rowId);
}

/// <summary>Role checks for lists.</summary>
public static class ListsAccess
{
    private static readonly string[] Ranks = ["viewer", "commenter", "editor", "manager", "owner"];

    public static int Rank(string? role) => role is null ? 0 : Array.IndexOf(Ranks, role) + 1;
    public static bool CanEdit(string? role) => Rank(role) >= Rank("editor");
    public static bool CanManage(string? role) => Rank(role) >= Rank("manager");
}
