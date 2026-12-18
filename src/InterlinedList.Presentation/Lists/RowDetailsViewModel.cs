using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Lists;

/// <summary>A history entry with a readable summary of what changed.</summary>
public sealed record RowHistoryItem(RowHistoryEntry Entry, string Summary)
{
    public long Version => Entry.Version;
    public string Actor => Entry.Actor?.Handle is { } h ? "@" + h : "Someone";
    public string When => Entry.CreatedAt;
    public bool CanRestore => Entry.Diff.Snapshot is not null;
}

/// <summary>
/// The row details pane (spec §8.4): a form honouring visibility rules and required fields,
/// comments with @mentions, and history with restore.
/// </summary>
public sealed partial class RowDetailsViewModel : ViewModelBase
{
    private readonly ListDetailViewModel _owner;
    private readonly ListsClient _lists;
    private readonly AppSession _session;

    public RowDetailsViewModel(ListDetailViewModel owner, ListsClient lists, RowViewModel row, AppSession session)
    {
        _owner = owner;
        _lists = lists;
        _session = session;
        Row = row;
        Form = new RowFormViewModel(owner.Fields.ToList(), row.Data);
    }

    public RowViewModel Row { get; }

    [ObservableProperty] private RowFormViewModel _form;
    [ObservableProperty] private string _newComment = "";
    [ObservableProperty] private RowComment? _editingComment;
    [ObservableProperty] private string _editingText = "";

    public ObservableCollection<RowComment> Comments { get; } = new();
    public ObservableCollection<RowHistoryItem> History { get; } = new();

    public bool CanEdit => _owner.CanEdit;
    public bool CanComment => _owner.CanComment;
    public string? MyUserId => _session.Me?.Id;

    /// <summary>The handles mentioned in the comment being written.</summary>
    public IReadOnlyList<string> NewCommentMentions => Mentions(NewComment);

    partial void OnNewCommentChanged(string value) => OnPropertyChanged(nameof(NewCommentMentions));

    public static IReadOnlyList<string> Mentions(string? text) =>
        Regex.Matches(text ?? "", @"(?<![\w@])@([A-Za-z0-9_]{1,30})").Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public Task LoadAsync() => RunAsync(async () =>
    {
        await LoadCommentsAsync();
        await LoadHistoryAsync();
    });

    /// <summary>Re-reads the form after a collaborator changed the row.</summary>
    public void Refresh() => Form = new RowFormViewModel(_owner.Fields.ToList(), Row.Data);

    /// <summary>Saves the changed fields (validated; hidden-by-rule fields aren't required).</summary>
    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        var changes = Form.TryBuildChanges(Row.Data);
        if (changes is null) { ErrorMessage = Form.Error; return false; }
        if (changes.Count == 0) return true;
        var ok = await _owner.SaveChangesAsync(Row, changes);
        if (ok)
        {
            Refresh();
            await RunAsync(LoadHistoryAsync, showBusy: false);
        }
        else if (_owner.LastError is { } e)
        {
            foreach (var (key, message) in e.FieldErrors)
                if (Form[key] is { } c) c.Error = message;
            ErrorMessage = _owner.ErrorMessage;
        }
        return ok;
    }

    // ── Comments ──

    private async Task LoadCommentsAsync()
    {
        var comments = await _lists.GetCommentsAsync(_owner.ListId, Row.Id);
        Comments.Clear();
        foreach (var c in comments.Data) Comments.Add(c);
    }

    [RelayCommand]
    public async Task<bool> AddCommentAsync()
    {
        var body = NewComment.Trim();
        if (body.Length == 0) return false;
        RowComment? comment = null;
        var ok = await RunAsync(async () => comment = await _lists.AddCommentAsync(_owner.ListId, Row.Id, body));
        if (!ok) return false;
        Comments.Add(comment!);
        NewComment = "";
        if (_owner.IsGitHub) await _owner.CommentOnIssueAsync(Row, body);
        return true;
    }

    [RelayCommand]
    private void BeginEditComment(RowComment comment)
    {
        EditingComment = comment;
        EditingText = comment.Body;
    }

    [RelayCommand]
    public async Task<bool> SaveCommentEditAsync()
    {
        if (EditingComment is not { } comment) return false;
        RowComment? updated = null;
        var ok = await RunAsync(async () => updated = await _lists.EditCommentAsync(_owner.ListId, Row.Id, comment.Id, EditingText.Trim()));
        if (!ok) return false;
        var i = Comments.IndexOf(comment);
        if (i >= 0) Comments[i] = updated!;
        EditingComment = null;
        return true;
    }

    public Task<bool> EditCommentAsync(RowComment comment, string body)
    {
        EditingComment = comment;
        EditingText = body;
        return SaveCommentEditAsync();
    }

    [RelayCommand]
    public async Task<bool> DeleteCommentAsync(RowComment comment)
    {
        var ok = await RunAsync(() => _lists.DeleteCommentAsync(_owner.ListId, Row.Id, comment.Id));
        if (ok) Comments.Remove(comment);
        return ok;
    }

    // ── History ──

    private async Task LoadHistoryAsync()
    {
        var page = await _lists.GetRowHistoryAsync(_owner.ListId, Row.Id, new PageRequest(50));
        History.Clear();
        foreach (var h in page.Data) History.Add(new RowHistoryItem(h, Describe(h)));
    }

    private string Describe(RowHistoryEntry h)
    {
        string Label(string key) => _owner.Fields.FirstOrDefault(f => f.Key == key)?.Label ?? key;
        string Value(string key, JsonElement v) =>
            _owner.Fields.FirstOrDefault(f => f.Key == key) is { } f ? FieldValues.Format(f, v) : JsonValues.Text(v);
        return h.Op switch
        {
            "create" => "Created the row",
            "delete" => "Deleted the row",
            "move" => "Moved the row",
            "restore" when h.Diff.After is null => "Restored the row",
            _ when h.Diff.After is { Count: > 0 } after => string.Join("; ", after.Select(kv =>
                $"{Label(kv.Key)}: {(h.Diff.Before is { } b && b.TryGetValue(kv.Key, out var old) && !JsonValues.IsEmpty(old) ? Value(kv.Key, old) : "empty")} → {(JsonValues.IsEmpty(kv.Value) ? "empty" : Value(kv.Key, kv.Value))}")),
            _ => h.Op,
        };
    }

    /// <summary>Restores the row's data to a recorded version.</summary>
    [RelayCommand]
    public async Task<bool> RestoreVersionAsync(RowHistoryItem item)
    {
        if (!item.CanRestore) return false;
        ListRow? restored = null;
        var ok = await RunAsync(async () =>
        {
            restored = await _lists.RestoreRowVersionAsync(_owner.ListId, Row.Id, item.Version);
            _owner.NoteVersion(restored);
            Row.Apply(restored);
            Refresh();
            await LoadHistoryAsync();
        });
        if (ok) StatusMessage = $"Restored version {item.Version}.";
        return ok;
    }
}
