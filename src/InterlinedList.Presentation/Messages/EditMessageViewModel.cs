using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Text;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Messages;

/// <summary>A visibility choice; wider options are disabled when editing a published message.</summary>
public sealed record VisibilityOption(string Key, string Label, bool IsEnabled);

/// <summary>
/// Edit dialog (spec §6.4): content, content warning, narrowing visibility, extra tags and
/// "also edit copies". Saves with <c>If-Match</c>; a stale version shows a conflict message.
/// </summary>
public sealed partial class EditMessageViewModel : ViewModelBase
{
    private static readonly string[] VisibilityOrder = ["public", "followers", "private"];

    private readonly MessageItemViewModel _item;
    private readonly MessageServices _s;
    private string? _etag;
    private string _originalVisibility = "public";
    private string _loadedContent = "";
    private string? _loadedWarning;
    private string _loadedTags = "";

    public EditMessageViewModel(MessageItemViewModel item, MessageServices services)
    {
        _item = item;
        _s = services;
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CharacterCount), nameof(CounterText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _content = "";
    [ObservableProperty] private string? _contentWarning;
    [ObservableProperty] private string _visibility = "public";
    [ObservableProperty] private string _extraTags = "";
    [ObservableProperty] private bool _syndicateEdit = true;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private bool _saved;
    [ObservableProperty] private IReadOnlyList<VisibilityOption> _visibilityOptions = [];

    public string MessageId => _item.Id;

    /// <summary>The version the edit is based on (<c>W/"n"</c>).</summary>
    public string? ETag => _etag;

    public bool IsCrossPosted => _item.IsCrossPosted;

    public string SyndicateEditNote => "Bluesky and X don't support edits; copies there stay as they were.";

    public int CharacterCount => MessageText.Length(Content);

    public long MaxLength => (long)(_s.Session.Settings?.Resolved.MessageSoftLimit
                                    ?? (long?)_s.Session.Limits?.Limits.MessageLength.SoftDefault ?? 666);

    public string CounterText => $"{CharacterCount} / {MaxLength}";

    /// <summary>Reads the latest version and its ETag.</summary>
    public Task<bool> LoadAsync() => RunAsync(async () =>
    {
        var response = await _s.Messages.GetAsync(_item.Id);
        var m = response.Value;
        _etag = response.ETag;
        _loadedContent = m.Content;
        _loadedWarning = m.ContentWarning;
        _originalVisibility = m.Visibility;
        var inline = MessageText.Hashtags(m.Content).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _loadedTags = string.Join(", ", m.Tags.Where(t => !inline.Contains(t.Tag)).Select(t => t.Display));
        Content = _loadedContent;
        ContentWarning = _loadedWarning;
        Visibility = m.Visibility;
        ExtraTags = _loadedTags;
        HasConflict = false;
        var narrowOnly = m.Status == "published";
        var rank = Array.IndexOf(VisibilityOrder, m.Visibility);
        VisibilityOptions = VisibilityOrder.Select((v, i) => new VisibilityOption(v, v switch
        {
            "public" => "Public",
            "followers" => "Followers",
            _ => "Only me",
        }, !narrowOnly || rank < 0 || i >= rank)).ToList();
    });

    private bool CanSave() => !IsBusy && Content.Trim().Length > 0 && CharacterCount <= MaxLength;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var changes = new Dictionary<string, object?>();
        if (Content != _loadedContent) changes["content"] = Content;
        var warning = string.IsNullOrWhiteSpace(ContentWarning) ? null : ContentWarning.Trim();
        if (warning != _loadedWarning) changes["content_warning"] = warning;
        if (Visibility != _originalVisibility) changes["visibility"] = Visibility;
        if (ExtraTags != _loadedTags)
        {
            var tags = MessageText.ParseExtraTags(ExtraTags);
            var max = (int)(_s.Session.Limits?.Limits.ExtraTagsPerMessage ?? 10);
            if (max > 0 && tags.Count > max) { ErrorMessage = $"Use up to {max} extra tags."; return; }
            changes["tags"] = tags;
        }
        if (changes.Count == 0) { Saved = true; return; }
        if (IsCrossPosted) changes["syndicate_edit"] = SyndicateEdit;

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var response = await _s.Messages.EditAsync(_item.Id, changes, _etag);
            _etag = response.ETag;
            _item.Apply(response.Value);
            _s.RaiseUpdated(response.Value);
            Saved = true;
            StatusMessage = "Saved.";
        }
        catch (ApiException e)
        {
            HasConflict = e.Is(ErrorCodes.VersionConflict);
            ErrorMessage = Services.ErrorPresenter.Describe(e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>After a conflict: load the other person's version (the edit here is discarded).</summary>
    [RelayCommand]
    private Task ReloadAsync() => LoadAsync();
}
