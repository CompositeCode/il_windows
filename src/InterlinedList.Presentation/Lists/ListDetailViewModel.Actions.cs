using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.Lists;

public sealed partial class ListDetailViewModel
{
    // ── View management (spec §8.5) ──

    /// <summary>The current table state as a view config: filter, one sort key, hidden columns, widths, order.</summary>
    public ViewConfig CurrentConfig(string kind)
    {
        var config = new ViewConfig
        {
            Filter = _appliedFilter is { } f ? RuleGroups.ToModel(RuleGroups.And(RuleGroups.FromModel(CurrentView?.Config.Filter), f)!) : CurrentView?.Config.Filter,
            Sort = SortField is { } s ? [new ViewConfigSortItem { Field = s, Direction = SortDescending ? "desc" : "asc" }] : CurrentView?.Config.Sort,
            HiddenColumns = Fields.Where(x => Columns.All(c => c.Key != x.Key)).Select(x => x.Key).ToList(),
            ColumnOrder = Columns.Select(c => c.Key).ToList(),
            ColumnWidths = Columns.ToDictionary(c => c.Key, c => (long)Math.Clamp(c.Width, 40, 2000)),
        };
        switch (kind)
        {
            case "kanban":
                config.KanbanField = CurrentView?.Config.KanbanField ?? Fields.FirstOrDefault(x => x.Type is FieldTypes.Select or FieldTypes.Priority)?.Key;
                // Kanban: column_order is the order of the field's options (the columns).
                config.ColumnOrder = Kanban?.Columns.Where(c => c.Value is not null).Select(c => c.Value!).ToList()
                    ?? (Fields.FirstOrDefault(x => x.Key == config.KanbanField) is { } kf ? FieldTypes.OptionsOf(kf).Select(o => o.Value).ToList() : null);
                break;
            case "calendar":
                config.DateField = CurrentView?.Config.DateField ?? Fields.FirstOrDefault(x => x.Type is FieldTypes.Date or FieldTypes.DateTime)?.Key;
                break;
            case "gallery":
                config.CoverField = CurrentView?.Config.CoverField ?? Fields.FirstOrDefault(x => x.Type == FieldTypes.Image)?.Key;
                break;
            case "tree":
                config.ParentField = CurrentView?.Config.ParentField ?? Fields.FirstOrDefault(x => x.Type == FieldTypes.ListRef && x.Validation?.ListId == ListId)?.Key;
                break;
        }
        return config;
    }

    /// <summary>Creates a view from the current state. Shared views need manager+.</summary>
    public async Task<View?> CreateViewAsync(string name, string kind = "table", bool shared = false, ViewConfig? config = null)
    {
        if (string.IsNullOrWhiteSpace(name)) { ErrorMessage = "Give the view a name."; return null; }
        if (shared && !CanManage) { ErrorMessage = "Only the list's managers can create shared views."; return null; }
        View? created = null;
        var ok = await RunAsync(async () =>
        {
            created = await _lists.CreateViewAsync(ListId, new ViewInput
            {
                Name = name.Trim(),
                Kind = kind,
                Scope = shared ? "shared" : "personal",
                Config = config ?? CurrentConfig(kind),
            });
            _appliedFilter = null;
            HasFilter = false;
            FilterBuilder.Clear();
            await LoadViewsAsync(selectInitial: false);
            ApplyView(SharedViews.Concat(PersonalViews).First(v => v.Id == created.Id));
            PageIndex = 0;
            IsKeysetMode = false;
            await LoadRowsAsync();
        });
        return ok ? created : null;
    }

    /// <summary>Saves the current state into the current view (personal, or shared for managers).</summary>
    [RelayCommand]
    public async Task<bool> SaveViewAsync()
    {
        if (CurrentView is not { } view) return false;
        if (!CanEditCurrentView) { ErrorMessage = "Only managers can change shared views. Fork it to make your own."; return false; }
        return await RunAsync(async () =>
        {
            var updated = await _lists.UpdateViewAsync(ListId, view.Id, new ViewInput { Config = CurrentConfig(view.Kind) });
            _appliedFilter = null;
            HasFilter = false;
            FilterBuilder.Clear();
            await LoadViewsAsync(selectInitial: false);
            ApplyView(SharedViews.Concat(PersonalViews).FirstOrDefault(v => v.Id == updated.Id) ?? updated);
            await LoadRowsAsync();
        });
    }

    public Task<bool> RenameViewAsync(View view, string name) => RunAsync(async () =>
    {
        await _lists.UpdateViewAsync(ListId, view.Id, new ViewInput { Name = name.Trim() });
        await LoadViewsAsync(selectInitial: false);
    });

    [RelayCommand]
    public async Task<bool> DeleteViewAsync(View view)
    {
        if (view.Scope == "shared" && !CanManage) { ErrorMessage = "Only the list's managers can delete shared views."; return false; }
        if (!await _dialogs.ConfirmAsync("Delete view?", $"Delete “{view.Name}”?", "Delete", destructive: true)) return false;
        return await RunAsync(async () =>
        {
            await _lists.DeleteViewAsync(ListId, view.Id);
            await LoadViewsAsync(selectInitial: CurrentView?.Id == view.Id);
            await LoadRowsAsync();
        });
    }

    /// <summary>Copies a (shared) view into a personal one and switches to it.</summary>
    [RelayCommand]
    public async Task<View?> ForkViewAsync(View view)
    {
        View? fork = null;
        var ok = await RunAsync(async () =>
        {
            fork = await _lists.ForkViewAsync(ListId, view.Id);
            await LoadViewsAsync(selectInitial: false);
            ApplyView(PersonalViews.FirstOrDefault(v => v.Id == fork.Id) ?? fork);
            await LoadRowsAsync();
        });
        return ok ? fork : null;
    }

    [RelayCommand]
    public Task<bool> MakeMyDefaultAsync(View view) => RunAsync(async () =>
    {
        await _lists.SetViewPrefsAsync(ListId, null, view.Id);
        Prefs = new ViewPrefs { DefaultViewId = view.Id, LastViewId = Prefs.LastViewId };
        StatusMessage = $"“{view.Name}” opens first for you.";
    });

    /// <summary>Makes a shared view the list's default (manager+).</summary>
    [RelayCommand]
    public async Task<bool> MakeDefaultForEveryoneAsync(View view)
    {
        if (view.Scope != "shared") { ErrorMessage = "Only shared views can be the default for everyone."; return false; }
        if (!CanManage) { ErrorMessage = "Only the list's managers can set the default view."; return false; }
        return await RunAsync(async () =>
        {
            await _lists.UpdateViewAsync(ListId, view.Id, new ViewInput { IsDefault = true });
            await LoadViewsAsync(selectInitial: false);
            StatusMessage = $"“{view.Name}” is now the default view for everyone.";
        });
    }

    public void ResizeColumn(string key, double width)
    {
        if (Columns.FirstOrDefault(c => c.Key == key) is not { } c) return;
        c.Width = Math.Clamp(width, 40, 2000);
        foreach (var row in Rows)
            if (row.Cell(key) is { } cell) cell.Width = c.Width;
    }

    [RelayCommand]
    public void HideColumn(string key)
    {
        if (Columns.FirstOrDefault(c => c.Key == key) is { } c)
        {
            Columns.Remove(c);
            RebuildRows();
        }
    }

    public void MoveColumn(string key, int newIndex)
    {
        var i = Columns.ToList().FindIndex(c => c.Key == key);
        if (i < 0) return;
        Columns.Move(i, Math.Clamp(newIndex, 0, Columns.Count - 1));
        RebuildRows();
    }

    // ── Fields window ──

    [ObservableProperty] private FieldsEditorViewModel? _fieldsEditor;

    [RelayCommand]
    public async Task<FieldsEditorViewModel> OpenFieldsEditorAsync()
    {
        var editor = new FieldsEditorViewModel(_lists, _dialogs, _clipboard);
        editor.SchemaChanged += async (_, _) => await RunAsync(ReloadFieldsAsync, showBusy: false);
        await editor.LoadAsync(ListId, readOnlySchema: IsGitHub || !CanEdit);
        FieldsEditor = editor;
        return editor;
    }

    // ── Settings, duplicate, template, transfer ──

    [ObservableProperty] private ListSettingsViewModel? _settings;

    [RelayCommand]
    public async Task<ListSettingsViewModel?> OpenSettingsAsync()
    {
        if (List is null) return null;
        var settings = new ListSettingsViewModel(_lists, List);
        await settings.LoadAsync();
        Settings = settings;
        return settings;
    }

    /// <summary>Saves title, description, folder, parent and visibility (<c>collaborative</c>/<c>searchable_rows</c> are hidden: no effect yet).</summary>
    [RelayCommand]
    public async Task<bool> SaveSettingsAsync()
    {
        if (Settings is not { } s || List is null) return false;
        if (s.Validate() is { } error) { ErrorMessage = error; return false; }
        var changes = s.Changes(List);
        if (changes.Count == 0) { Settings = null; return true; }
        var ok = await RunAsync(async () =>
        {
            await _lists.UpdateListAsync(ListId, changes);
            ApplyList(await _lists.GetListAsync(ListId));
        });
        if (ok) Settings = null;
        return ok;
    }

    public async Task<List?> DuplicateAsync(string? title, bool includeRows, bool open = true)
    {
        if (!_session.Gate.Can(Core.Gating.Actions.CreateList))
        {
            ErrorMessage = Core.Gating.CapabilityGate.Explain(_session.Gate.Check(Core.Gating.Actions.CreateList).Reason);
            return null;
        }
        List? copy = null;
        var ok = await RunAsync(async () => copy = await _lists.DuplicateListAsync(ListId, string.IsNullOrWhiteSpace(title) ? null : title.Trim(), includeRows));
        if (!ok) return null;
        _ = _session.RefreshCapabilitiesAsync();
        if (open) _navigation.NavigateTo(Pages.ListDetail, copy!.Id);
        return copy;
    }

    public async Task<ListTemplate?> SaveAsTemplateAsync(string name, bool includeRows)
    {
        if (string.IsNullOrWhiteSpace(name)) { ErrorMessage = "Give the template a name."; return null; }
        ListTemplate? template = null;
        var ok = await RunAsync(async () => template = await _lists.SaveAsTemplateAsync(ListId, name.Trim(), includeRows));
        if (ok) StatusMessage = $"Saved “{template!.Name}” to your templates.";
        return template;
    }

    /// <summary>Gives the list to someone else; you keep manager.</summary>
    public async Task<bool> TransferAsync(string handle)
    {
        if (string.IsNullOrWhiteSpace(handle)) { ErrorMessage = "Enter the new owner's handle."; return false; }
        if (!await _dialogs.ConfirmAsync("Transfer ownership?",
                $"@{handle.TrimStart('@')} will own “{Title}”. You'll stay on as a manager.", "Transfer", destructive: true))
            return false;
        return await RunAsync(async () =>
        {
            await _lists.TransferListAsync(ListId, handle.Trim());
            ApplyList(await _lists.GetListAsync(ListId));
            StatusMessage = $"@{handle.TrimStart('@')} now owns this list.";
            _ = _session.RefreshCapabilitiesAsync();
        });
    }

    // ── Connections and child lists ──

    public ObservableCollection<ListConnection> Connections { get; } = new();
    public ObservableCollection<ListGraphNodesItem> ChildLists { get; } = new();
    /// <summary>Other lists I can see, for the Connect lists dialog.</summary>
    public ObservableCollection<ListGraphNodesItem> OtherLists { get; } = new();

    [RelayCommand]
    public Task<bool> LoadRelationsAsync() => RunAsync(async () =>
    {
        var connections = await _lists.GetConnectionsAsync(ListId);
        Connections.Clear();
        foreach (var c in connections.Data) Connections.Add(c);
        var graph = await _lists.GetGraphAsync();
        ChildLists.Clear();
        foreach (var n in graph.Nodes.Where(n => n.ParentListId == ListId)) ChildLists.Add(n);
        OtherLists.Clear();
        foreach (var n in graph.Nodes.Where(n => n.Id != ListId).OrderBy(n => n.Title)) OtherLists.Add(n);
    }, showBusy: false);

    public Task<bool> ConnectAsync(string targetListId, string? label, bool outgoing = true) => RunAsync(async () =>
    {
        if (outgoing) await _lists.ConnectAsync(ListId, targetListId, string.IsNullOrWhiteSpace(label) ? null : label.Trim());
        else await _lists.ConnectAsync(targetListId, ListId, string.IsNullOrWhiteSpace(label) ? null : label.Trim());
        await LoadRelationsAsync();
    });

    [RelayCommand]
    public Task<bool> DisconnectAsync(ListConnection connection) => RunAsync(async () =>
    {
        await _lists.DisconnectAsync(connection.Id);
        Connections.Remove(connection);
    });

    /// <summary>Creates a child list of this one.</summary>
    public async Task<List?> AddChildListAsync(string title, bool open = false)
    {
        if (string.IsNullOrWhiteSpace(title)) { ErrorMessage = "Give the list a title."; return null; }
        List? child = null;
        var ok = await RunAsync(async () =>
        {
            child = await _lists.CreateListAsync(new ListCreateRequest { Title = title.Trim(), ParentListId = ListId, Visibility = List?.Visibility == "public" ? "private" : List?.Visibility });
            await LoadRelationsAsync();
        });
        if (!ok) return null;
        _ = _session.RefreshCapabilitiesAsync();
        if (open) _navigation.NavigateTo(Pages.ListDetail, child!.Id);
        return child;
    }

    [RelayCommand]
    private void OpenBreadcrumb(ListBreadcrumbsItem crumb) => _navigation.NavigateTo(Pages.ListDetail, crumb.Id);

    [RelayCommand]
    private void OpenRelatedList(string listId) => _navigation.NavigateTo(Pages.ListDetail, listId);

    // ── Watch, share, links ──

    [RelayCommand]
    public Task<bool> ToggleWatchAsync() => RunAsync(async () =>
    {
        if (Watching) await _lists.UnwatchAsync(ListId);
        else await _lists.WatchAsync(ListId);
        Watching = !Watching;
        StatusMessage = Watching ? "You'll be told about changes to this list." : "You stopped watching this list.";
    });

    [RelayCommand]
    public Task ShareAsync() => _share.ShowAsync(new ShareTarget("lists", ListId, Title));

    [RelayCommand]
    private void CopyPublicUrl()
    {
        if (PublicUrl is { } url) { _clipboard.SetText(url); StatusMessage = "Link copied."; }
    }

    [RelayCommand]
    private void CopyRssUrl()
    {
        _clipboard.SetText(RssUrl);
        StatusMessage = "Feed link copied.";
    }

    // ── Export ──

    [ObservableProperty] private string? _exportDownloadUrl;

    /// <summary>Exports as csv, json or md: small lists save inline, large ones become a tracked job with a toast.</summary>
    public async Task<bool> ExportAsync(string format)
    {
        var extension = format == "md" ? ".md" : "." + format;
        ListExportResult? result = null;
        if (!await RunAsync(async () => result = await _lists.ExportAsync(ListId, format))) return false;
        if (result!.IsInline)
        {
            await using var stream = await _files.PickSaveAsync(Safe(Title) + extension, extension);
            if (stream is null) return false;
            var bytes = Encoding.UTF8.GetBytes(result.Content ?? "");
            await stream.WriteAsync(bytes);
            StatusMessage = "Exported.";
            return true;
        }
        StatusMessage = "Preparing your export…";
        Job? job = null;
        if (!await RunAsync(async () => job = await _jobs.WaitAsync(result.ExportId!, isImport: false), showBusy: false)) return false;
        if (job!.Status != "ready")
        {
            ErrorMessage = "The export failed. Try again.";
            return false;
        }
        ExportDownloadUrl = job.DownloadUrl;
        StatusMessage = "Your export is ready.";
        _notifier.Show("Export ready", $"“{Title}” is ready to download.", job.DownloadUrl);
        return true;
    }

    [RelayCommand]
    private Task OpenExportDownloadAsync() =>
        ExportDownloadUrl is { } url ? _launcher.OpenAsync(new Uri(url)) : Task.CompletedTask;

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "list" : cleaned;
    }

    // ── Delete, create from ──

    [RelayCommand]
    public async Task<bool> DeleteListAsync()
    {
        if (!IsOwner) { ErrorMessage = "Only the owner can delete this list."; return false; }
        if (!await _dialogs.ConfirmAsync("Delete list?", $"Delete “{Title}”? You can restore it from Deleted for 30 days.", "Delete", destructive: true))
            return false;
        var ok = await RunAsync(() => _lists.DeleteListAsync(ListId));
        if (!ok) return false;
        _ = _session.RefreshCapabilitiesAsync();
        await CloseAsync();
        _navigation.NavigateTo(Pages.Lists);
        return true;
    }

    [RelayCommand]
    private void CreateFrom() => _navigation.NavigateTo(Pages.CreateFrom, CreateFromSource.List(ListId, Title));

    [RelayCommand]
    private void CreateFromSelectedRows()
    {
        var ids = SelectedRows.Select(r => r.Id).ToList();
        if (ids.Count == 0) { ErrorMessage = "Select some rows first."; return; }
        _navigation.NavigateTo(Pages.CreateFrom, CreateFromSource.Rows(ListId, ids));
    }

    // ── GitHub-backed lists (spec §8.8) ──

    [ObservableProperty] private bool _isSyncing;
    public ObservableCollection<GitHubLabel> GitHubLabels { get; } = new();
    public ObservableCollection<GitHubUser> GitHubAssignees { get; } = new();

    /// <summary>Queues a refresh; the result arrives as <c>list.synced</c> or <c>list.sync_failed</c>.</summary>
    [RelayCommand]
    public async Task<bool> RefreshFromGitHubAsync()
    {
        if (!IsGitHub) return false;
        var ok = await RunAsync(() => _lists.SyncAsync(ListId));
        if (ok)
        {
            IsSyncing = true;
            StatusMessage = "Refreshing from GitHub…";
        }
        return ok;
    }

    /// <summary>Label and assignee pickers for a GitHub-backed list.</summary>
    [RelayCommand]
    public Task<bool> LoadGitHubPickersAsync() => RunAsync(async () =>
    {
        if (List?.Github?.Repo is not { } repo || repo.Split('/') is not [var owner, var name]) return;
        var labels = await _github.GetLabelsAsync(owner, name);
        var assignees = await _github.GetAssigneesAsync(owner, name);
        GitHubLabels.Clear();
        foreach (var l in labels) GitHubLabels.Add(l);
        GitHubAssignees.Clear();
        foreach (var a in assignees) GitHubAssignees.Add(a);
    }, showBusy: false);

    /// <summary>Comments on a GitHub-backed row go to the issue.</summary>
    public async Task<bool> CommentOnIssueAsync(RowViewModel row, string body)
    {
        if (List?.Github?.Repo is not { } repo || repo.Split('/') is not [var owner, var name] || !long.TryParse(row.Row.ExternalRef, out var number))
            return false;
        return await RunAsync(() => _github.CommentAsync(owner, name, number, body));
    }
}
