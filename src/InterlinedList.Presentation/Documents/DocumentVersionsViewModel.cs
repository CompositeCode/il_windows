using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Documents;

/// <summary>A version in the list.</summary>
public sealed class VersionItemViewModel(DocumentVersion version)
{
    public DocumentVersion Version { get; } = version;
    public string Id => Version.Id;
    public bool IsNamed => Version.Kind == "named";
    public string Label => Version.Label is { Length: > 0 } l ? l : IsNamed ? "Named version" : "Automatic snapshot";
    public string Kind => IsNamed ? "Named" : "Automatic";
    public string CreatedAt => Version.CreatedAt;
    public bool CanRestore => Version.HasContent;
}

/// <summary>
/// The Versions pane (spec §7.5): automatic snapshots and named versions, Save (with a name),
/// View (read-only, with a diff against the current content) and Restore (the server keeps the
/// current content as a "Before restore" version).
/// </summary>
public sealed partial class DocumentVersionsViewModel(DocumentsClient documents, IDialogService dialogs) : ViewModelBase
{
    private string? _documentId;
    private string? _role;

    [ObservableProperty] private string _newVersionName = "";
    [ObservableProperty] private VersionItemViewModel? _viewing;
    [ObservableProperty] private string? _viewingMarkdown;
    [ObservableProperty] private bool _showDiff;

    public ObservableCollection<VersionItemViewModel> Versions { get; } = new();
    public ObservableCollection<DiffLine> Diff { get; } = new();

    public bool CanSave => DocumentRoles.CanEdit(_role);
    public bool CanRestore => DocumentRoles.CanEdit(_role);

    /// <summary>Supplies the current Markdown for the diff (the editor asks the bridge or reads the API).</summary>
    public Func<Task<string>>? CurrentMarkdown { get; set; }

    /// <summary>Raised after a restore that changed the content, so the editor reloads.</summary>
    public event EventHandler<DocumentVersionRestored>? Restored;

    public async Task LoadAsync(string documentId, string? role)
    {
        _documentId = documentId;
        _role = role;
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanRestore));
        await RefreshAsync();
    }

    [RelayCommand]
    public Task RefreshAsync() => _documentId is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var list = await documents.ListVersionsAsync(_documentId);
        // Update in place rather than clearing, so a refresh from a realtime event doesn't
        // empty the list the person is looking at.
        var ordered = list.OrderByDescending(v => v.CreatedAt, StringComparer.Ordinal).ToList();
        for (var i = Versions.Count - 1; i >= 0; i--)
            if (ordered.All(v => v.Id != Versions[i].Id)) Versions.RemoveAt(i);
        for (var i = 0; i < ordered.Count; i++)
        {
            var existing = Versions.FirstOrDefault(v => v.Id == ordered[i].Id);
            if (existing is null) Versions.Insert(Math.Min(i, Versions.Count), new VersionItemViewModel(ordered[i]));
            else if (Versions.IndexOf(existing) != i) Versions.Move(Versions.IndexOf(existing), Math.Min(i, Versions.Count - 1));
        }
    }, showBusy: false);

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_documentId is null || !CanSave) return;
        var name = NewVersionName.Trim();
        await RunAsync(async () =>
        {
            var saved = await documents.SaveVersionAsync(_documentId, name.Length == 0 ? null : name);
            if (Versions.All(v => v.Id != saved.Id)) Versions.Insert(0, new VersionItemViewModel(saved));
            NewVersionName = "";
            StatusMessage = name.Length == 0 ? "Version saved." : $"Saved “{name}”.";
        });
    }

    [RelayCommand]
    private async Task ViewAsync(VersionItemViewModel? item)
    {
        if (_documentId is null || item is null) return;
        await RunAsync(async () =>
        {
            var version = await documents.GetVersionAsync(_documentId, item.Id);
            Viewing = item;
            ViewingMarkdown = version.Markdown ?? "";
            await BuildDiffAsync();
        });
    }

    [RelayCommand]
    private void CloseView()
    {
        Viewing = null;
        ViewingMarkdown = null;
        Diff.Clear();
    }

    partial void OnShowDiffChanged(bool value) => _ = BuildDiffAsync();

    private async Task BuildDiffAsync()
    {
        Diff.Clear();
        if (!ShowDiff || ViewingMarkdown is null) return;
        var current = CurrentMarkdown is not null ? await CurrentMarkdown()
            : _documentId is not null ? (await documents.GetAsync(_documentId)).Markdown : "";
        foreach (var line in MarkdownMerge.Diff(ViewingMarkdown, current)) Diff.Add(line);
    }

    [RelayCommand]
    private async Task RestoreAsync(VersionItemViewModel? item)
    {
        if (_documentId is null || item is null || !CanRestore) return;
        if (!item.CanRestore)
        {
            ErrorMessage = "This version has no stored content, so it can't be restored.";
            return;
        }
        var ok = await dialogs.ConfirmAsync("Restore this version?",
            $"The document goes back to “{item.Label}”. The current content is kept as a “Before restore” version, so you can undo this.",
            "Restore", "Cancel");
        if (!ok) return;
        await RunAsync(async () =>
        {
            var result = await documents.RestoreVersionAsync(_documentId, item.Id);
            StatusMessage = result.Changed
                ? $"Restored “{item.Label}”. The previous content is saved as “Before restore”."
                : "That version matches the current content; nothing changed.";
            CloseView();
            await RefreshAsync();
            if (result.Changed) Restored?.Invoke(this, result);
        });
    }
}
