using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Lists;

public enum ListFilter { My, Shared, Watching, Deleted, All }

public enum ListsOverview { Cards, Grid, Tree, Erd }

/// <summary>A folder in the folder pane, with its children.</summary>
public sealed partial class FolderNode : ObservableObject
{
    public required ListFolder Folder { get; init; }
    public string Id => Folder.Id;
    public string Name => Folder.Name;
    public long ListCount => Folder.ListCount ?? 0;
    public ObservableCollection<FolderNode> Children { get; } = new();
    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _watching;
}

/// <summary>A list in the Tree overview (parent/child hierarchy).</summary>
public sealed class ListTreeNode
{
    public required List List { get; init; }
    public string Title => List.Title;
    public ObservableCollection<ListTreeNode> Children { get; } = new();
}

/// <summary>A box in the entity diagram: a list and its fields.</summary>
public sealed class ErdNode
{
    public required ListGraphNodesItem List { get; init; }
    public string Id => List.Id;
    public string Title => List.Title;
    public IReadOnlyList<string> FieldLines => List.Fields.Select(f => $"{f.Label} · {Core.Lists.FieldTypes.Label(f.Type)}").ToList();
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 220;
    public double Height => 36 + 20 * Math.Max(1, List.Fields.Count);
}

/// <summary>A line in the entity diagram: a connection, parent→child, or a link-to-row field.</summary>
public sealed class ErdEdge
{
    public required ListGraphEdgesItem Edge { get; init; }
    public string Kind => Edge.Kind;
    public string? Label => Edge.Label;
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double LabelX => (X1 + X2) / 2;
    public double LabelY => (Y1 + Y2) / 2;
}

/// <summary>
/// The Lists workspace (spec §8.1): filters, folders, search, the Cards/Grid/Tree/Entity
/// diagram overviews, the New list wizard, Import CSV, and Free usage ("1 of 1 lists").
/// </summary>
public sealed partial class ListsWorkspaceViewModel : ViewModelBase
{
    private readonly ListsClient _lists;
    private readonly JobsClient _jobs;
    private readonly AiClient _ai;
    private readonly GitHubClient _github;
    private readonly MediaUploader _uploader;
    private readonly AppSession _session;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IFilePicker _files;
    private readonly IShareDialogService _share;
    private string? _cursor;

    public ListsWorkspaceViewModel(ListsClient lists, JobsClient jobs, AiClient ai, GitHubClient github, MediaUploader uploader,
        AppSession session, INavigationService navigation, IDialogService dialogs, IFilePicker files, IShareDialogService share)
    {
        _lists = lists;
        _jobs = jobs;
        _ai = ai;
        _github = github;
        _uploader = uploader;
        _session = session;
        _navigation = navigation;
        _dialogs = dialogs;
        _files = files;
        _share = share;
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSession.Plan) or nameof(AppSession.Gate)) NotifyUsage();
        };
    }

    [ObservableProperty] private ListFilter _filter = ListFilter.My;
    [ObservableProperty] private ListsOverview _overview = ListsOverview.Cards;
    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private FolderNode? _selectedFolder;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private NewListWizardViewModel? _wizard;
    [ObservableProperty] private double _importProgress;
    [ObservableProperty] private bool _isImporting;

    public ObservableCollection<List> Lists { get; } = new();
    public ObservableCollection<FolderNode> Folders { get; } = new();
    public ObservableCollection<ListTreeNode> TreeRoots { get; } = new();
    public ObservableCollection<ErdNode> ErdNodes { get; } = new();
    public ObservableCollection<ErdEdge> ErdEdges { get; } = new();

    public IReadOnlyList<FolderNode> AllFolders => Flatten(Folders).ToList();

    public bool IsDeletedFilter => Filter == ListFilter.Deleted;

    // ── Free usage ──

    public bool IsFreePlan => _session.Plan?.Plan == "free";

    /// <summary>"1 of 1 lists" on the Free plan; empty on Standard.</summary>
    public string UsageText => _session.Plan is { Plan: "free" } p ? $"{p.Usage.Lists} of {p.FreeLimits.Lists} lists" : "";

    public bool CanCreateList => _session.Gate.Can(Actions.CreateList);

    public string CreateListDenial => _session.Gate.Check(Actions.CreateList) is { Allowed: false } gate
        ? gate.Reason == "limit_reached" && _session.Plan is { } plan
            ? $"Free plan: {plan.Usage.Lists} of {plan.FreeLimits.Lists} lists used — Upgrade"
            : gate.Explanation ?? ""
        : "";

    public string? UpgradeUrl => _session.Plan?.UpgradeUrl;

    private void NotifyUsage()
    {
        OnPropertyChanged(nameof(IsFreePlan));
        OnPropertyChanged(nameof(UsageText));
        OnPropertyChanged(nameof(CanCreateList));
        OnPropertyChanged(nameof(CreateListDenial));
        OnPropertyChanged(nameof(UpgradeUrl));
    }

    partial void OnFilterChanged(ListFilter value) => OnPropertyChanged(nameof(IsDeletedFilter));

    public override Task OnNavigatedToAsync(object? parameter) => LoadAsync();

    // ── Loading ──

    private static string ScopeOf(ListFilter filter) => filter switch
    {
        ListFilter.Shared => "shared",
        ListFilter.Watching => "watching",
        ListFilter.Deleted => "trash",
        ListFilter.All => "all",
        _ => "mine",
    };

    private ListsQuery Query() => new(ScopeOf(Filter), SelectedFolder?.Id, SearchText);

    [RelayCommand]
    public Task<bool> LoadAsync() => RunAsync(async () =>
    {
        await LoadFoldersAsync();
        await LoadListsAsync();
        await RefreshOverviewAsync();
        NotifyUsage();
    });

    private async Task LoadListsAsync()
    {
        var page = await _lists.GetListsAsync(Query(), new PageRequest(50));
        Lists.Clear();
        foreach (var l in page.Data) Lists.Add(l);
        _cursor = page.PageInfo.NextCursor;
        HasMore = page.PageInfo.HasMore;
    }

    [RelayCommand]
    public Task<bool> LoadMoreAsync() => RunAsync(async () =>
    {
        if (!HasMore || _cursor is null) return;
        var page = await _lists.GetListsAsync(Query(), new PageRequest(50, _cursor));
        foreach (var l in page.Data) Lists.Add(l);
        _cursor = page.PageInfo.NextCursor;
        HasMore = page.PageInfo.HasMore;
    }, showBusy: false);

    public Task<bool> SetFilterAsync(ListFilter filter)
    {
        Filter = filter;
        return RunAsync(async () => { await LoadListsAsync(); await RefreshOverviewAsync(); });
    }

    [RelayCommand]
    private Task ChangeFilterAsync(string filter) => SetFilterAsync(Enum.Parse<ListFilter>(filter));

    [RelayCommand]
    public Task<bool> SearchAsync() => RunAsync(LoadListsAsync);

    [RelayCommand]
    public Task<bool> SelectFolderAsync(FolderNode? folder)
    {
        SelectedFolder = folder;
        return RunAsync(async () => { await LoadListsAsync(); await RefreshOverviewAsync(); });
    }

    // ── Overview modes ──

    public Task<bool> SetOverviewAsync(ListsOverview mode)
    {
        Overview = mode;
        return RunAsync(RefreshOverviewAsync);
    }

    [RelayCommand]
    private Task ChangeOverviewAsync(string mode) => SetOverviewAsync(Enum.Parse<ListsOverview>(mode));

    private async Task RefreshOverviewAsync()
    {
        switch (Overview)
        {
            case ListsOverview.Tree:
                BuildTree();
                break;
            case ListsOverview.Erd:
                await LoadGraphAsync();
                break;
        }
    }

    /// <summary>Parent/child hierarchy of the lists shown (children whose parent isn't shown are roots).</summary>
    private void BuildTree()
    {
        TreeRoots.Clear();
        var nodes = Lists.ToDictionary(l => l.Id, l => new ListTreeNode { List = l });
        foreach (var l in Lists)
        {
            if (l.ParentListId is { } p && nodes.TryGetValue(p, out var parent) && p != l.Id) parent.Children.Add(nodes[l.Id]);
            else TreeRoots.Add(nodes[l.Id]);
        }
    }

    /// <summary>The entity diagram from <c>GET /v1/lists/graph</c>: a layered layout of lists and their links.</summary>
    private async Task LoadGraphAsync()
    {
        var graph = await _lists.GetGraphAsync();
        ErdNodes.Clear();
        ErdEdges.Clear();
        var nodes = graph.Nodes.Select(n => new ErdNode { List = n }).ToDictionary(n => n.Id);

        // Layer by parent depth; connected components side by side.
        int Depth(ListGraphNodesItem n, int guard = 0) =>
            n.ParentListId is { } p && nodes.TryGetValue(p, out var parent) && guard < 32 ? 1 + Depth(parent.List, guard + 1) : 0;
        const double columnGap = 280, rowGap = 40, margin = 24;
        foreach (var layer in nodes.Values.GroupBy(n => Depth(n.List)).OrderBy(g => g.Key))
        {
            var y = margin;
            foreach (var n in layer.OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                n.X = margin + layer.Key * columnGap;
                n.Y = y;
                y += n.Height + rowGap;
            }
        }
        foreach (var n in nodes.Values) ErdNodes.Add(n);
        foreach (var e in graph.Edges)
        {
            if (!nodes.TryGetValue(e.From, out var a) || !nodes.TryGetValue(e.To, out var b)) continue;
            var leftToRight = a.X <= b.X;
            ErdEdges.Add(new ErdEdge
            {
                Edge = e,
                X1 = leftToRight ? a.X + a.Width : a.X,
                Y1 = a.Y + 18,
                X2 = leftToRight ? b.X : b.X + b.Width,
                Y2 = b.Y + 18,
            });
        }
    }

    public double ErdWidth => ErdNodes.Count == 0 ? 0 : ErdNodes.Max(n => n.X + n.Width) + 24;
    public double ErdHeight => ErdNodes.Count == 0 ? 0 : ErdNodes.Max(n => n.Y + n.Height) + 24;

    // ── Folders ──

    private async Task LoadFoldersAsync()
    {
        var folders = (await _lists.GetFoldersAsync()).Data;
        var selected = SelectedFolder?.Id;
        Folders.Clear();
        var nodes = folders.ToDictionary(f => f.Id, f => new FolderNode { Folder = f });
        foreach (var f in folders)
        {
            if (f.ParentId is { } p && nodes.TryGetValue(p, out var parent)) parent.Children.Add(nodes[f.Id]);
            else Folders.Add(nodes[f.Id]);
        }
        SelectedFolder = selected is null ? null : nodes.GetValueOrDefault(selected);
        OnPropertyChanged(nameof(AllFolders));
    }

    private static IEnumerable<FolderNode> Flatten(IEnumerable<FolderNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    public FolderNode? FindFolder(string id) => AllFolders.FirstOrDefault(f => f.Id == id);

    public async Task<ListFolder?> CreateFolderAsync(string name, string? parentId = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) { ErrorMessage = "Use 1 to 80 characters for the folder name."; return null; }
        ListFolder? folder = null;
        var ok = await RunAsync(async () =>
        {
            folder = await _lists.CreateFolderAsync(name.Trim(), parentId);
            await LoadFoldersAsync();
        });
        return ok ? folder : null;
    }

    [RelayCommand]
    private async Task NewFolderAsync(FolderNode? parent)
    {
        var name = await _dialogs.PromptAsync("New folder", "Folder name (up to 80 characters)");
        if (name is not null) await CreateFolderAsync(name, parent?.Id);
    }

    public Task<bool> RenameFolderAsync(FolderNode folder, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) { ErrorMessage = "Use 1 to 80 characters for the folder name."; return Task.FromResult(false); }
        return RunAsync(async () =>
        {
            await _lists.RenameFolderAsync(folder.Id, name.Trim());
            await LoadFoldersAsync();
        });
    }

    [RelayCommand]
    private async Task PromptRenameFolderAsync(FolderNode folder)
    {
        var name = await _dialogs.PromptAsync("Rename folder", "New name", folder.Name);
        if (name is not null) await RenameFolderAsync(folder, name);
    }

    public Task<bool> MoveFolderAsync(FolderNode folder, string? parentId) => RunAsync(async () =>
    {
        await _lists.MoveFolderAsync(folder.Id, parentId);
        await LoadFoldersAsync();
    });

    /// <summary>
    /// Deletes a folder. <paramref name="keepContents"/> moves its lists and subfolders to the
    /// parent (<c>contents=keep</c>); otherwise they're deleted too (lists go to Deleted).
    /// </summary>
    public async Task<bool> DeleteFolderAsync(FolderNode folder, bool keepContents)
    {
        if (!keepContents && !await _dialogs.ConfirmAsync("Delete folder and contents?",
                $"Delete “{folder.Name}”, its subfolders and their lists? Lists can be restored from Deleted for 30 days.", "Delete all", destructive: true))
            return false;
        var ok = await RunAsync(async () =>
        {
            await _lists.DeleteFolderAsync(folder.Id, keepContents);
            if (SelectedFolder?.Id == folder.Id) SelectedFolder = null;
            await LoadFoldersAsync();
            await LoadListsAsync();
        });
        if (ok) _ = _session.RefreshCapabilitiesAsync();
        return ok;
    }

    [RelayCommand]
    private Task DeleteFolderKeepContentsAsync(FolderNode folder) => DeleteFolderAsync(folder, true);

    [RelayCommand]
    private Task DeleteFolderAndContentsAsync(FolderNode folder) => DeleteFolderAsync(folder, false);

    [RelayCommand]
    public Task ShareFolderAsync(FolderNode folder) => _share.ShowAsync(new ShareTarget("list-folders", folder.Id, folder.Name));

    [RelayCommand]
    public Task<bool> ToggleWatchFolderAsync(FolderNode folder) => RunAsync(async () =>
    {
        if (folder.Watching) await _lists.UnwatchFolderAsync(folder.Id);
        else await _lists.WatchFolderAsync(folder.Id);
        folder.Watching = !folder.Watching;
    });

    public Task<bool> MoveListToFolderAsync(List list, string? folderId) => RunAsync(async () =>
    {
        await _lists.UpdateListAsync(list.Id, new Dictionary<string, object?> { ["folder_id"] = folderId });
        await LoadFoldersAsync();
        await LoadListsAsync();
    });

    // ── Lists ──

    [RelayCommand]
    public void OpenList(List list)
    {
        if (Filter == ListFilter.Deleted) return;
        _navigation.NavigateTo(Pages.ListDetail, list.Id);
    }

    [RelayCommand]
    public async Task<bool> RestoreListAsync(List list)
    {
        var ok = await RunAsync(async () =>
        {
            await _lists.RestoreListAsync(list.Id);
            Lists.Remove(list);
        });
        if (ok)
        {
            StatusMessage = $"Restored “{list.Title}”.";
            await _session.RefreshCapabilitiesAsync();
        }
        return ok;
    }

    [RelayCommand]
    public async Task<bool> DeleteListAsync(List list)
    {
        if (!await _dialogs.ConfirmAsync("Delete list?", $"Delete “{list.Title}”? You can restore it from Deleted for 30 days.", "Delete", destructive: true))
            return false;
        var ok = await RunAsync(async () =>
        {
            await _lists.DeleteListAsync(list.Id);
            Lists.Remove(list);
        });
        if (ok) await _session.RefreshCapabilitiesAsync();
        return ok;
    }

    [RelayCommand]
    public Task ShareListAsync(List list) => _share.ShowAsync(new ShareTarget("lists", list.Id, list.Title));

    // ── New list ──

    /// <summary>Opens the New list wizard; says so first when the Free limit is reached.</summary>
    [RelayCommand]
    public async Task<NewListWizardViewModel?> NewListAsync()
    {
        if (!CanCreateList)
        {
            ErrorMessage = CreateListDenial;
            return null;
        }
        var wizard = new NewListWizardViewModel(_lists, _ai, _github, _session);
        wizard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewListWizardViewModel.Created) && wizard.Created is { } created)
            {
                Wizard = null;
                _navigation.NavigateTo(Pages.ListDetail, created.Id);
            }
        };
        await wizard.LoadAsync();
        Wizard = wizard;
        return wizard;
    }

    [RelayCommand]
    private void CloseWizard() => Wizard = null;

    // ── Import CSV to a new list ──

    /// <summary>
    /// Creates a list from a CSV/TSV: upload (<c>purpose: import</c>), <c>POST /v1/imports
    /// {kind: list_csv}</c> (no mapping: columns come from the header row), wait, then open it.
    /// </summary>
    [RelayCommand]
    public async Task<string?> ImportCsvAsync()
    {
        if (!CanCreateList) { ErrorMessage = CreateListDenial; return null; }
        var files = await _files.PickFilesAsync([".csv", ".tsv"], multiple: false);
        if (files.Count == 0) return null;
        string? listId = null;
        IsImporting = true;
        var ok = await RunAsync(async () =>
        {
            var media = await _uploader.UploadAsync(files[0], "import", new Progress<double>(p => ImportProgress = p), waitForReady: false);
            var started = await _jobs.StartImportAsync("list_csv", media.Id);
            var job = await _jobs.WaitAsync(started.ImportId, isImport: true);
            if (job.Status == "failed")
                throw new ApiException(System.Net.HttpStatusCode.UnprocessableEntity, "import_failed", "The import failed: " + string.Join("; ", job.Errors ?? ["unknown error"]));
            if (job.Stats is { } stats && stats.TryGetValue("list_id", out var id)) listId = id.GetString();
        });
        IsImporting = false;
        if (!ok) return null;
        await _session.RefreshCapabilitiesAsync();
        await RunAsync(LoadListsAsync, showBusy: false);
        if (listId is not null) _navigation.NavigateTo(Pages.ListDetail, listId);
        return listId;
    }
}
