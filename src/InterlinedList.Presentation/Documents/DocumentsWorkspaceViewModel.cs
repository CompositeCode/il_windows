using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Documents;

/// <summary>
/// The Documents workspace (spec §7.1–§7.9): tabs (My documents, Shared with me, Watching, All,
/// Trash), the folder tree, search, the New document dialog, folder and document actions, and
/// the Free plan usage indicator.
/// </summary>
public sealed partial class DocumentsWorkspaceViewModel : ViewModelBase
{
    public const int MaxFolderNameLength = 80;

    private readonly DocumentsClient _documents;
    private readonly AppSession _session;
    private readonly DocumentActions _actions;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly Func<NewDocumentViewModel> _newDocumentFactory;
    private readonly Func<PublishDialogViewModel> _publish;
    private string? _nextCursor;
    private int _loadGeneration;
    private CancellationTokenSource? _searchCts;

    public DocumentsWorkspaceViewModel(DocumentsClient documents, AppSession session, DocumentActions actions,
        IDialogService dialogs, INavigationService navigation, Func<NewDocumentViewModel> newDocument,
        Func<PublishDialogViewModel> publish)
    {
        _documents = documents;
        _session = session;
        _actions = actions;
        _dialogs = dialogs;
        _navigation = navigation;
        _newDocumentFactory = newDocument;
        _publish = publish;
        _selectedTab = DocumentsTab.All[0];
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSession.Plan) or nameof(AppSession.Gate)) RefreshUsage();
        };
        RefreshUsage();
    }

    public IReadOnlyList<DocumentsTab> Tabs => DocumentsTab.All;

    [ObservableProperty] private DocumentsTab _selectedTab;
    [ObservableProperty] private FolderNodeViewModel? _selectedFolder;
    [ObservableProperty] private DocumentItemViewModel? _selectedDocument;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string? _usageText;
    [ObservableProperty] private bool _canCreate = true;
    [ObservableProperty] private string? _createDisabledReason;
    [ObservableProperty] private NewDocumentViewModel? _newDocument;

    /// <summary>Folders at the top of the tree.</summary>
    public ObservableCollection<FolderNodeViewModel> RootFolders { get; } = new();

    public ObservableCollection<DocumentItemViewModel> Documents { get; } = new();

    public bool IsTrash => SelectedTab.Scope == DocumentScopes.Trash;
    public bool ShowsFolders => SelectedTab.Scope == DocumentScopes.Mine;

    /// <summary>Raised when the New document dialog should open (its VM is <see cref="NewDocument"/>).</summary>
    public event EventHandler<NewDocumentViewModel>? NewDocumentRequested;

    /// <summary>Raised when the Publish dialog should open for a document.</summary>
    public event EventHandler<PublishDialogViewModel>? PublishRequested;

    /// <summary>Raised for "Open in new window"; the shell opens a window on the editor page.</summary>
    public event EventHandler<string>? OpenInNewWindowRequested;

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is string scope && Tabs.FirstOrDefault(t => t.Scope == scope) is { } tab && tab != SelectedTab)
            SelectedTab = tab; // reloads
        else
            await RefreshAsync();
    }

    /// <summary>Every folder as a picker choice, with its path.</summary>
    public IReadOnlyList<FolderOption> FolderOptions() =>
        RootFolders.SelectMany(r => Paths(r, "")).ToList();

    private static IEnumerable<FolderOption> Paths(FolderNodeViewModel node, string prefix)
    {
        var path = prefix.Length == 0 ? node.Name : prefix + " / " + node.Name;
        yield return new FolderOption(node.Id, path);
        foreach (var c in node.Children)
        foreach (var p in Paths(c, path))
            yield return p;
    }

    public IEnumerable<FolderNodeViewModel> AllFolders() => RootFolders.SelectMany(r => r.SelfAndDescendants());

    public FolderNodeViewModel? FindFolder(string? id) => id is null ? null : AllFolders().FirstOrDefault(f => f.Id == id);

    // ── Loading ──

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await RunAsync(async () =>
        {
            if (ShowsFolders) await LoadTreeAsync();
            await LoadDocumentsAsync(reset: true);
        });
    }

    private async Task LoadTreeAsync()
    {
        var tree = await _documents.GetTreeAsync();
        var selectedId = SelectedFolder?.Id;
        var nodes = tree.Folders.ToDictionary(f => f.Id, f => new FolderNodeViewModel(f));
        RootFolders.Clear();
        foreach (var node in nodes.Values.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (node.ParentId is { } p && nodes.TryGetValue(p, out var parent)) parent.Children.Add(node);
            else RootFolders.Add(node);
        }
        foreach (var node in nodes.Values)
            node.DocumentCount = tree.Documents.Count(d => d.FolderId == node.Id);
        SelectedFolder = selectedId is null ? null : FindFolder(selectedId);
    }

    private async Task LoadDocumentsAsync(bool reset)
    {
        // Only the newest load shows: a tab change can overtake a search still in flight.
        var generation = reset ? Interlocked.Increment(ref _loadGeneration) : Volatile.Read(ref _loadGeneration);
        var folderId = ShowsFolders ? SelectedFolder?.Id : null;
        var page = await _documents.ListAsync(SelectedTab.Scope, folderId, SearchText, new PageRequest(50, reset ? null : _nextCursor));
        if (generation != Volatile.Read(ref _loadGeneration)) return;
        if (reset) Documents.Clear();
        var me = _session.Me?.Id;
        foreach (var meta in page.Data)
            Documents.Add(new DocumentItemViewModel(meta, me, IsTrash));
        _nextCursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        HasMore = _nextCursor is not null;
    }

    [RelayCommand]
    private Task LoadMoreAsync() => _nextCursor is null ? Task.CompletedTask : RunAsync(() => LoadDocumentsAsync(reset: false));

    partial void OnSelectedTabChanged(DocumentsTab value)
    {
        OnPropertyChanged(nameof(IsTrash));
        OnPropertyChanged(nameof(ShowsFolders));
        _ = RefreshAsync();
    }

    partial void OnSelectedFolderChanged(FolderNodeViewModel? value)
    {
        if (ShowsFolders && !IsBusy) _ = RunAsync(() => LoadDocumentsAsync(reset: true));
    }

    /// <summary>Search as you type (title and content), after a short pause.</summary>
    partial void OnSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _ = Task.Delay(SearchDelay, cts.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            await RunAsync(() => LoadDocumentsAsync(reset: true), showBusy: false);
        }, UiScheduler.Current()).Unwrap();
    }

    /// <summary>How long search waits after typing stops.</summary>
    public TimeSpan SearchDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    [RelayCommand]
    private Task SearchAsync() => RunAsync(() => LoadDocumentsAsync(reset: true));

    // ── Usage and gating ──

    private void RefreshUsage()
    {
        var plan = _session.Plan;
        UsageText = plan is { Plan: "free" } && plan.FreeLimits.Documents > 0
            ? $"{plan.Usage.Documents} of {plan.FreeLimits.Documents} documents"
            : null;
        var gate = _session.Gate.Check(Actions.CreateDocument);
        CanCreate = gate.Allowed;
        CreateDisabledReason = gate.Allowed ? null
            : gate.Reason == "limit_reached" && plan is not null && plan.FreeLimits.Documents > 0
                ? $"Free plan: {plan.Usage.Documents} of {plan.FreeLimits.Documents} documents used. Upgrade to Standard to create more."
                : gate.Explanation;
    }

    // ── Creating ──

    /// <summary>Opens the New document dialog (or says why not, before the person starts).</summary>
    [RelayCommand]
    private async Task NewDocumentAsync()
    {
        RefreshUsage();
        if (!CanCreate)
        {
            ErrorMessage = CreateDisabledReason;
            return;
        }
        var vm = _newDocumentFactory();
        // The folder picker needs the tree, which only the My documents tab shows.
        if (!AllFolders().Any()) await RunAsync(LoadTreeAsync, showBusy: false);
        await vm.LoadAsync(FolderOptions(), SelectedFolder?.Id);
        vm.DocumentCreated += (_, doc) =>
        {
            NewDocument = null;
            _navigation.NavigateTo(Pages.DocumentEditor, doc.Id);
        };
        NewDocument = vm;
        NewDocumentRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    private Task AddDefaultTemplatesAsync() => RunAsync(async () =>
    {
        var seeded = await _documents.SeedDefaultTemplatesAsync();
        StatusMessage = seeded.Created.Count == 0
            ? "You already have the default templates."
            : $"Added {seeded.Created.Count} templates. They're under Start from in New document.";
        if (ShowsFolders) await LoadTreeAsync();
    });

    // ── Folders ──

    /// <summary>New folder at the top level, or a subfolder of <paramref name="parent"/>.</summary>
    [RelayCommand]
    private async Task NewFolderAsync(FolderNodeViewModel? parent)
    {
        var name = await AskFolderNameAsync(parent is null ? "New folder" : $"New folder in “{parent.Name}”", null);
        if (name is null) return;
        await RunAsync(async () =>
        {
            await _documents.CreateFolderAsync(name, parent?.Id);
            await LoadTreeAsync();
        });
    }

    [RelayCommand]
    private async Task RenameFolderAsync(FolderNodeViewModel? folder)
    {
        if (folder is null) return;
        var name = await AskFolderNameAsync("Rename folder", folder.Name);
        if (name is null || name == folder.Name) return;
        await RunAsync(async () =>
        {
            folder.Apply(await _documents.RenameFolderAsync(folder.Id, name));
        });
    }

    /// <summary>Moves a folder (drag-and-drop or Move…); <paramref name="parentId"/> null is the top level.</summary>
    public async Task<bool> MoveFolderAsync(FolderNodeViewModel folder, string? parentId)
    {
        if (folder.ParentId == parentId) return true;
        if (parentId is not null && folder.SelfAndDescendants().Any(f => f.Id == parentId))
        {
            ErrorMessage = "A folder can't move into itself or one of its subfolders.";
            return false;
        }
        return await RunAsync(async () =>
        {
            await _documents.MoveFolderAsync(folder.Id, parentId);
            await LoadTreeAsync();
        });
    }

    [RelayCommand]
    private async Task DeleteFolderAsync(FolderNodeViewModel? folder)
    {
        if (folder is null) return;
        var target = FindFolder(folder.ParentId)?.Name is { } parentName ? $"“{parentName}”" : "the top level";
        var ok = await _dialogs.ConfirmAsync("Delete folder?",
            $"“{folder.Name}” will be deleted. The documents and folders in it move to {target}; nothing is deleted with it.",
            "Delete", "Cancel", destructive: true);
        if (!ok) return;
        await RunAsync(async () =>
        {
            await _documents.DeleteFolderAsync(folder.Id);
            if (SelectedFolder?.SelfAndDescendants().Any(f => f.Id == folder.Id) == true) SelectedFolder = null;
            await LoadTreeAsync();
            await LoadDocumentsAsync(reset: true);
        });
    }

    [RelayCommand]
    private Task ExportFolderAsync(FolderNodeViewModel? folder) => folder is null ? Task.CompletedTask : RunAsync(async () =>
    {
        StatusMessage = $"Exporting “{folder.Name}”…";
        StatusMessage = await _actions.ExportFolderAsync(folder.Id, folder.Name);
    });

    [RelayCommand]
    private Task ShareFolderAsync(FolderNodeViewModel? folder) =>
        folder is null ? Task.CompletedTask : _actions.ShareFolderAsync(folder.Id, folder.Name);

    private async Task<string?> AskFolderNameAsync(string title, string? current)
    {
        var name = (await _dialogs.PromptAsync(title, "Folder name (up to 80 characters)", current))?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (name.Length > MaxFolderNameLength)
        {
            ErrorMessage = $"Folder names can be up to {MaxFolderNameLength} characters.";
            return null;
        }
        return name;
    }

    // ── Documents ──

    [RelayCommand]
    private void Open(DocumentItemViewModel? item)
    {
        if (item is null || item.InTrash) return;
        _navigation.NavigateTo(Pages.DocumentEditor, item.Id);
    }

    [RelayCommand]
    private void OpenInNewWindow(DocumentItemViewModel? item)
    {
        if (item is not null && !item.InTrash) OpenInNewWindowRequested?.Invoke(this, item.Id);
    }

    /// <summary>Moves a document (drag-and-drop or Move…); null is the top level.</summary>
    public async Task<bool> MoveDocumentAsync(DocumentItemViewModel item, string? folderId)
    {
        if (item.FolderId == folderId) return true;
        return await RunAsync(async () =>
        {
            item.Apply(await _documents.MoveAsync(item.Id, folderId));
            if (ShowsFolders)
            {
                if (SelectedFolder is not null && SelectedFolder.Id != folderId) Documents.Remove(item);
                await LoadTreeAsync();
            }
        });
    }

    [RelayCommand]
    private async Task RenameDocumentAsync(DocumentItemViewModel? item)
    {
        if (item is null) return;
        var title = (await _dialogs.PromptAsync("Rename document", "Title", item.Title))?.Trim();
        if (string.IsNullOrEmpty(title) || title == item.Title) return;
        if (title.Length > NewDocumentViewModel.MaxTitleLength)
        {
            ErrorMessage = $"Titles can be up to {NewDocumentViewModel.MaxTitleLength} characters.";
            return;
        }
        await RunAsync(async () => item.Apply(await _documents.RenameAsync(item.Id, title)));
    }

    public Task<bool> SetVisibilityAsync(DocumentItemViewModel item, string visibility) =>
        item.Visibility == visibility
            ? Task.FromResult(true)
            : RunAsync(async () => item.Apply(await _documents.SetVisibilityAsync(item.Id, visibility)));

    [RelayCommand]
    private Task ShareDocumentAsync(DocumentItemViewModel? item) =>
        item is null ? Task.CompletedTask : _actions.ShareDocumentAsync(item.Id, item.Title);

    public Task<bool> ExportDocumentAsync(DocumentItemViewModel item, string format) => RunAsync(async () =>
    {
        if (format == ExportFormats.Pdf) StatusMessage = $"Preparing a PDF of “{item.Title}”…";
        StatusMessage = await _actions.ExportDocumentAsync(item.Id, item.Title, format) ?? StatusMessage;
    });

    [RelayCommand]
    private void CreateFrom(DocumentItemViewModel? item)
    {
        if (item is not null) _actions.CreateFromDocument(item.Id, item.Title);
    }

    /// <summary>Publish / Blog post (owner only): opens the Publish dialog.</summary>
    [RelayCommand]
    private async Task PublishAsync(DocumentItemViewModel? item)
    {
        if (item is null) return;
        var vm = _publish();
        await vm.LoadAsync(item.Id);
        if (vm.ErrorMessage is not null && vm.Document is null)
        {
            ErrorMessage = vm.ErrorMessage;
            return;
        }
        vm.Completed += async (_, meta) =>
        {
            if (meta is not null) item.Apply(meta);
            else await RunAsync(() => LoadDocumentsAsync(reset: true), showBusy: false);
        };
        PublishRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    private async Task DeleteDocumentAsync(DocumentItemViewModel? item)
    {
        if (item is null) return;
        if (!item.IsOwner)
        {
            ErrorMessage = "Only the owner can delete a document.";
            return;
        }
        var extra = item.IsBlog ? " It's also taken off your blog (a scheduled post is cancelled)." : "";
        if (!await _dialogs.ConfirmAsync("Move to Trash?",
                $"“{item.Title}” moves to Trash. You can restore it from there.{extra}", "Move to Trash", "Cancel", destructive: true))
            return;
        await RunAsync(async () =>
        {
            await _documents.DeleteAsync(item.Id);
            Documents.Remove(item);
            _ = _session.RefreshCapabilitiesAsync();
            if (ShowsFolders) await LoadTreeAsync();
        });
    }

    /// <summary>Restores from Trash. Restoring counts against Free limits, so it checks first.</summary>
    [RelayCommand]
    private async Task RestoreDocumentAsync(DocumentItemViewModel? item)
    {
        if (item is null) return;
        RefreshUsage();
        if (!CanCreate)
        {
            ErrorMessage = CreateDisabledReason;
            return;
        }
        await RunAsync(async () =>
        {
            await _documents.RestoreAsync(item.Id);
            Documents.Remove(item);
            StatusMessage = $"Restored “{item.Title}”.";
            _ = _session.RefreshCapabilitiesAsync();
        });
    }
}

internal static class UiScheduler
{
    /// <summary>The UI scheduler when there is one (WinUI), otherwise the default (tests).</summary>
    public static TaskScheduler Current() =>
        SynchronizationContext.Current is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
}
