using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Documents;

/// <summary>Roles on a document, lowest to highest.</summary>
public static class DocumentRoles
{
    public const string Viewer = "viewer";
    public const string Commenter = "commenter";
    public const string Editor = "editor";
    public const string Manager = "manager";
    public const string Owner = "owner";

    public static int Rank(string? role) => role switch
    {
        Owner => 4,
        Manager => 3,
        Editor => 2,
        Commenter => 1,
        _ => 0,
    };

    public static bool CanEdit(string? role) => Rank(role) >= 2;
    public static bool CanManage(string? role) => Rank(role) >= 3;
    public static bool CanComment(string? role) => Rank(role) >= 1;
}

/// <summary>A row in the document list.</summary>
public sealed partial class DocumentItemViewModel : ObservableObject
{
    public DocumentItemViewModel(DocumentMeta meta, string? myUserId, bool inTrash = false)
    {
        Meta = meta;
        MyUserId = myUserId;
        InTrash = inTrash;
        Apply(meta);
    }

    public DocumentMeta Meta { get; private set; }
    public string? MyUserId { get; }
    public bool InTrash { get; }
    public string Id => Meta.Id;

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _visibility = "";
    [ObservableProperty] private string? _folderId;

    public string VisibilityLabel => DocumentVisibility.Label(Visibility);
    public string Role => Meta.MyRole ?? (Meta.OwnerId == MyUserId ? DocumentRoles.Owner : DocumentRoles.Viewer);
    public bool IsOwner => Role == DocumentRoles.Owner;
    public bool CanManage => DocumentRoles.CanManage(Role);
    public bool CanEdit => DocumentRoles.CanEdit(Role);

    /// <summary>Shared indicator: someone else's document, or one I own that's in a shared scope.</summary>
    public bool IsShared => MyUserId is not null && Meta.OwnerId != MyUserId;

    public string? OwnerHandle => Meta.OwnerHandle;
    public string Path => Meta.Path;
    public DateTimeOffset UpdatedAt => Meta.UpdatedAt;
    public string BlogStatus => Meta.Blog?.Status ?? "";
    public bool IsBlog => BlogStatus is "published" or "scheduled";
    public string BlogLabel => BlogStatus switch { "published" => "Blog", "scheduled" => "Scheduled", _ => "" };
    public string SharedLabel => IsShared ? (OwnerHandle is { Length: > 0 } h ? $"Shared by @{h}" : "Shared") : "";

    public void Apply(DocumentMeta meta)
    {
        Meta = meta;
        Title = meta.Title;
        Visibility = meta.Visibility;
        FolderId = meta.FolderId;
        OnPropertyChanged(nameof(VisibilityLabel));
        OnPropertyChanged(nameof(IsBlog));
        OnPropertyChanged(nameof(BlogLabel));
        OnPropertyChanged(nameof(Path));
    }

    partial void OnVisibilityChanged(string value) => OnPropertyChanged(nameof(VisibilityLabel));
}

/// <summary>A folder in the tree (folders are flat from the API; the tree is built from <c>parent_id</c>).</summary>
public sealed partial class FolderNodeViewModel : ObservableObject
{
    public FolderNodeViewModel(DocFolder folder) => Apply(folder);

    public DocFolder Folder { get; private set; } = null!;
    public string Id => Folder.Id;
    public string? ParentId => Folder.ParentId;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private int _documentCount;
    [ObservableProperty] private bool _isExpanded = true;

    /// <summary>Templates folders (<c>is_templates</c>, or named <c>_templates</c>).</summary>
    public bool IsTemplates => Folder.IsTemplates == true || Folder.Name == "_templates";

    public ObservableCollection<FolderNodeViewModel> Children { get; } = new();

    public void Apply(DocFolder folder)
    {
        Folder = folder;
        Name = folder.Name;
        OnPropertyChanged(nameof(IsTemplates));
    }

    /// <summary>This folder and every folder below it.</summary>
    public IEnumerable<FolderNodeViewModel> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Children)
        foreach (var n in child.SelfAndDescendants())
            yield return n;
    }
}

/// <summary>A choice in a folder picker: <c>null</c> id is the top level.</summary>
public sealed record FolderOption(string? Id, string Path)
{
    public override string ToString() => Path;
}

/// <summary>A choice in "Start from": <c>null</c> id is a blank document.</summary>
public sealed record TemplateOption(string? Id, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A visibility choice with its label.</summary>
public sealed record VisibilityOption(string Value, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<VisibilityOption> All { get; } =
    [
        new(DocumentVisibility.Private, "Private"),
        new(DocumentVisibility.Link, "Anyone with the link"),
        new(DocumentVisibility.Public, "Public"),
    ];
}

/// <summary>A workspace tab (spec §7.1).</summary>
public sealed record DocumentsTab(string Scope, string Label)
{
    public override string ToString() => Label;

    public static IReadOnlyList<DocumentsTab> All { get; } =
    [
        new(DocumentScopes.Mine, "My documents"),
        new(DocumentScopes.Shared, "Shared with me"),
        new(DocumentScopes.Watching, "Watching"),
        new(DocumentScopes.All, "All"),
        new(DocumentScopes.Trash, "Trash"),
    ];
}
