using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

/// <summary>A choice in a picker (folder, parent list, visibility).</summary>
public sealed record Choice(string? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// List settings (spec §8.6): title, description, folder, parent and visibility.
/// <c>collaborative</c> and <c>searchable_rows</c> are stored but have no effect yet, so they're not offered.
/// </summary>
public sealed partial class ListSettingsViewModel : ObservableObject
{
    private readonly ListsClient _lists;
    private readonly List _list;

    public ListSettingsViewModel(ListsClient lists, List list)
    {
        _lists = lists;
        _list = list;
        _title = list.Title;
        _description = list.Description;
        _visibility = list.Visibility;
        _folderId = list.FolderId;
        _parentListId = list.ParentListId;
    }

    public static IReadOnlyList<Choice> Visibilities { get; } =
    [
        new("private", "Private"),
        new("link", "Anyone with the link"),
        new("public", "Public"),
    ];

    [ObservableProperty] private string _title;
    [ObservableProperty] private string? _description;
    [ObservableProperty] private string _visibility;
    [ObservableProperty] private string? _folderId;
    [ObservableProperty] private string? _parentListId;
    [ObservableProperty] private string? _error;

    public ObservableCollection<Choice> Folders { get; } = new();
    public ObservableCollection<Choice> Parents { get; } = new();

    public bool IsOwner => _list.MyRole == "owner";

    public async Task LoadAsync()
    {
        Folders.Clear();
        Folders.Add(new Choice(null, "No folder"));
        Parents.Clear();
        Parents.Add(new Choice(null, "No parent"));
        try
        {
            if (IsOwner)
                foreach (var f in (await _lists.GetFoldersAsync()).Data.OrderBy(f => f.Name)) Folders.Add(new Choice(f.Id, f.Name));
            var graph = await _lists.GetGraphAsync();
            var descendants = Descendants(graph, _list.Id);
            foreach (var n in graph.Nodes.Where(n => n.Id != _list.Id && !descendants.Contains(n.Id) && ListsAccess.CanEdit(n.MyRole)).OrderBy(n => n.Title))
                Parents.Add(new Choice(n.Id, n.Title));
        }
        catch (ApiException e)
        {
            Error = e.Message;
        }
    }

    private static HashSet<string> Descendants(ListGraph graph, string id)
    {
        var result = new HashSet<string>();
        var queue = new Queue<string>([id]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in graph.Nodes.Where(n => n.ParentListId == current))
                if (result.Add(child.Id)) queue.Enqueue(child.Id);
        }
        return result;
    }

    public string? Validate()
    {
        Error = string.IsNullOrWhiteSpace(Title) ? "Give the list a title."
            : Title.Trim().Length > 200 ? "Use at most 200 characters for the title."
            : Description?.Length > 5000 ? "Use at most 5,000 characters for the description."
            : null;
        return Error;
    }

    /// <summary>The keys that changed (null clears folder/parent).</summary>
    public Dictionary<string, object?> Changes(List current)
    {
        var changes = new Dictionary<string, object?>();
        if (Title.Trim() != current.Title) changes["title"] = Title.Trim();
        var description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
        if (description != current.Description) changes["description"] = description;
        if (Visibility != current.Visibility) changes["visibility"] = Visibility;
        if (IsOwner && FolderId != current.FolderId) changes["folder_id"] = FolderId;
        if (ParentListId != current.ParentListId) changes["parent_list_id"] = ParentListId;
        return changes;
    }
}
