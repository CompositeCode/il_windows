using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Documents;

/// <summary>A comment with its replies.</summary>
public sealed partial class CommentViewModel : ObservableObject
{
    public CommentViewModel(DocComment comment, string? myUserId, bool canModerate)
    {
        Comment = comment;
        MyUserId = myUserId;
        CanModerate = canModerate;
        _body = comment.Body;
        _resolvedAt = comment.ResolvedAt;
    }

    public DocComment Comment { get; }
    public string? MyUserId { get; }
    public bool CanModerate { get; }
    public string Id => Comment.Id;
    public string AuthorName => Comment.Author.DisplayName is { Length: > 0 } n ? n : "@" + Comment.Author.Handle;
    public string AuthorHandle => "@" + Comment.Author.Handle;
    public string CreatedAt => Comment.CreatedAt;
    public string? Quote => Comment.Anchor?.Quote;
    public bool HasQuote => !string.IsNullOrEmpty(Quote);
    public bool IsReply => Comment.ParentId is not null;
    public bool IsMine => MyUserId is not null && Comment.Author.Id == MyUserId;
    public bool CanEdit => IsMine;
    public bool CanDelete => IsMine || CanModerate;

    [ObservableProperty] private string _body;
    [ObservableProperty] private string? _resolvedAt;
    [ObservableProperty] private string _replyDraft = "";
    [ObservableProperty] private string _editDraft = "";
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _quoteFound = true;

    public bool IsResolved => ResolvedAt is not null;
    partial void OnResolvedAtChanged(string? value) => OnPropertyChanged(nameof(IsResolved));

    public ObservableCollection<CommentViewModel> Replies { get; } = new();
}

/// <summary>A person suggested for an @mention.</summary>
public sealed record MentionSuggestion(string Handle, string DisplayName)
{
    public override string ToString() => $"{DisplayName} (@{Handle})";
}

/// <summary>
/// The Comments pane (spec §7.4): top-level comments anchored to a quote of the selection
/// (≤ 500 characters, a snapshot rather than a position), replies, edit own, delete (author or
/// manager), Resolve / Reopen, Show resolved, and @mention suggestions.
/// </summary>
public sealed partial class DocumentCommentsViewModel(DocumentsClient documents, ApiClient api, AppSession session, IDialogService dialogs)
    : ViewModelBase
{
    public const int MaxQuoteLength = 500;
    public const int MaxBodyLength = 5000;
    private static readonly Regex MentionToken = new(@"(?:^|\s)@([A-Za-z0-9_]{1,30})$", RegexOptions.CultureInvariant);

    private string? _documentId;
    private string? _role;
    private CancellationTokenSource? _mentionCts;

    [ObservableProperty] private bool _showResolved;
    [ObservableProperty] private string _draft = "";
    [ObservableProperty] private string? _draftQuote;

    public ObservableCollection<CommentViewModel> Threads { get; } = new();
    public ObservableCollection<MentionSuggestion> Mentions { get; } = new();

    public bool CanComment => DocumentRoles.CanComment(_role);

    /// <summary>Asked to find a quote in the document; the editor highlights it ("not found" is normal).</summary>
    public event EventHandler<string>? HighlightRequested;

    public async Task LoadAsync(string documentId, string? role, CancellationToken ct = default)
    {
        _documentId = documentId;
        _role = role;
        OnPropertyChanged(nameof(CanComment));
        await RefreshAsync();
    }

    [RelayCommand]
    public Task RefreshAsync() => _documentId is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var all = await documents.ListCommentsAsync(_documentId, ShowResolved);
        var me = session.Me?.Id;
        var moderate = DocumentRoles.CanManage(_role);
        var byId = all.ToDictionary(c => c.Id, c => new CommentViewModel(c, me, moderate));
        Threads.Clear();
        foreach (var c in all.OrderBy(c => c.CreatedAt, StringComparer.Ordinal))
        {
            var vm = byId[c.Id];
            if (c.ParentId is { } p && byId.TryGetValue(p, out var parent)) parent.Replies.Add(vm);
            else if (c.ParentId is null) Threads.Add(vm);
        }
    });

    partial void OnShowResolvedChanged(bool value) => _ = RefreshAsync();

    /// <summary>Starts a comment on the selected text (from the editor's selection or <c>commentQuote</c>).</summary>
    public void StartComment(string? quote)
    {
        quote = quote?.Trim();
        DraftQuote = string.IsNullOrEmpty(quote) ? null : quote.Length > MaxQuoteLength ? quote[..MaxQuoteLength] : quote;
    }

    [RelayCommand]
    private void ClearQuote() => DraftQuote = null;

    [RelayCommand]
    private async Task AddAsync()
    {
        if (_documentId is null || string.IsNullOrWhiteSpace(Draft)) return;
        if (Draft.Length > MaxBodyLength)
        {
            ErrorMessage = $"Comments can be up to {MaxBodyLength} characters.";
            return;
        }
        await RunAsync(async () =>
        {
            var created = await documents.AddCommentAsync(_documentId, Draft.Trim(), DraftQuote);
            Threads.Add(new CommentViewModel(created, session.Me?.Id, DocumentRoles.CanManage(_role)));
            Draft = "";
            DraftQuote = null;
            Mentions.Clear();
        });
    }

    [RelayCommand]
    private async Task ReplyAsync(CommentViewModel? thread)
    {
        if (_documentId is null || thread is null || string.IsNullOrWhiteSpace(thread.ReplyDraft)) return;
        await RunAsync(async () =>
        {
            var reply = await documents.AddCommentAsync(_documentId, thread.ReplyDraft.Trim(), null, thread.Id);
            thread.Replies.Add(new CommentViewModel(reply, session.Me?.Id, DocumentRoles.CanManage(_role)));
            thread.ReplyDraft = "";
        });
    }

    [RelayCommand]
    private void BeginEdit(CommentViewModel? comment)
    {
        if (comment is null || !comment.CanEdit) return;
        comment.EditDraft = comment.Body;
        comment.IsEditing = true;
    }

    [RelayCommand]
    private async Task SaveEditAsync(CommentViewModel? comment)
    {
        if (_documentId is null || comment is null || string.IsNullOrWhiteSpace(comment.EditDraft)) return;
        await RunAsync(async () =>
        {
            var updated = await documents.EditCommentAsync(_documentId, comment.Id, comment.EditDraft.Trim());
            comment.Body = updated.Body;
            comment.IsEditing = false;
        });
    }

    [RelayCommand]
    private void CancelEdit(CommentViewModel? comment)
    {
        if (comment is not null) comment.IsEditing = false;
    }

    [RelayCommand]
    private async Task DeleteAsync(CommentViewModel? comment)
    {
        if (_documentId is null || comment is null || !comment.CanDelete) return;
        if (!await dialogs.ConfirmAsync("Delete comment?", "This can't be undone.", "Delete", "Cancel", destructive: true)) return;
        await RunAsync(async () =>
        {
            await documents.DeleteCommentAsync(_documentId, comment.Id);
            if (!Threads.Remove(comment))
                foreach (var t in Threads) if (t.Replies.Remove(comment)) break;
        });
    }

    [RelayCommand]
    private Task ResolveAsync(CommentViewModel? comment) => SetResolvedAsync(comment, true);

    [RelayCommand]
    private Task ReopenAsync(CommentViewModel? comment) => SetResolvedAsync(comment, false);

    private Task SetResolvedAsync(CommentViewModel? comment, bool resolved) =>
        _documentId is null || comment is null ? Task.CompletedTask : RunAsync(async () =>
        {
            var result = await documents.ResolveCommentAsync(_documentId, comment.Id, resolved);
            comment.ResolvedAt = resolved ? result.ResolvedAt ?? DateTimeOffset.UtcNow.ToString("O") : null;
            if (resolved && !ShowResolved) Threads.Remove(comment);
        });

    [RelayCommand]
    private void Highlight(CommentViewModel? comment)
    {
        if (comment?.Quote is { Length: > 0 } q) HighlightRequested?.Invoke(this, q);
    }

    /// <summary>Marks which quotes still appear in the document (the pane dims the others).</summary>
    public void MarkQuotes(string documentText)
    {
        var flat = Regex.Replace(documentText, @"\s+", " ");
        foreach (var t in Threads)
            t.QuoteFound = !t.HasQuote || flat.Contains(Regex.Replace(t.Quote!, @"\s+", " "), StringComparison.Ordinal);
    }

    // ── @mentions ──

    partial void OnDraftChanged(string value)
    {
        var match = MentionToken.Match(value);
        _mentionCts?.Cancel();
        if (!match.Success)
        {
            Mentions.Clear();
            return;
        }
        var cts = _mentionCts = new CancellationTokenSource();
        _ = SuggestAsync(match.Groups[1].Value, cts.Token);
    }

    private async Task SuggestAsync(string prefix, CancellationToken ct)
    {
        try
        {
            await Task.Delay(150, ct);
            var result = await api.GetAsync<JsonElement>("/v1/search",
                RequestOptions.WithQuery(("type", "people"), ("q", prefix), ("limit", 8)), ct);
            if (ct.IsCancellationRequested) return;
            Mentions.Clear();
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var person = item.TryGetProperty("user", out var u) ? u : item;
                    var handle = person.TryGetProperty("handle", out var h) ? h.GetString() : null;
                    var name = person.TryGetProperty("display_name", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrEmpty(handle)) Mentions.Add(new MentionSuggestion(handle, name ?? handle));
                }
            }
        }
        catch (Exception)
        {
            // Suggestions are a convenience; typing the handle still works.
        }
    }

    /// <summary>Replaces the @prefix being typed with the chosen handle.</summary>
    [RelayCommand]
    private void InsertMention(MentionSuggestion? suggestion)
    {
        if (suggestion is null) return;
        var match = MentionToken.Match(Draft);
        if (!match.Success) return;
        var at = match.Groups[1].Index - 1;
        Draft = Draft[..at] + "@" + suggestion.Handle + " ";
        Mentions.Clear();
    }
}
