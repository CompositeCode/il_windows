using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Gating;
using InterlinedList.Core.Links;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.CreateFrom;

public enum CreateFromStep { ChooseResult, EditPreview }

/// <summary>A proposed column: rename, change type, show/hide or remove.</summary>
public sealed partial class PreviewFieldViewModel : ObservableObject
{
    public PreviewFieldViewModel(Field field)
    {
        Field = field;
        _label = field.Label;
        _type = field.Type;
        _isShown = !field.Hidden;
    }

    public Field Field { get; }
    public string Key => Field.Key;
    [ObservableProperty] private string _label;
    [ObservableProperty] private string _type;
    [ObservableProperty] private bool _isShown;

    public IReadOnlyList<string> TypeChoices => FieldTypes.All;

    /// <summary>The field as it will be created.</summary>
    public Field ToField(long order)
    {
        var f = Core.Json.IlJson.Deserialize<Field>(Core.Json.IlJson.Serialize(Field))!;
        f.Label = Label.Trim();
        f.Type = Type;
        f.Hidden = !IsShown;
        f.DisplayOrder = order;
        if (!FieldTypes.HasOptions(Type)) f.Options = null;
        return f;
    }
}

/// <summary>One cell of the preview grid: text plus a type-mismatch flag.</summary>
public sealed partial class PreviewCellViewModel : ObservableObject
{
    public required string Key { get; init; }
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string? _error;
    public bool HasError => Error is not null;
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
}

public sealed class PreviewRowViewModel
{
    public required int Index { get; init; }
    /// <summary>Only the first 50 rows are editable; the rest are included as-is.</summary>
    public required bool IsEditable { get; init; }
    public ObservableCollection<PreviewCellViewModel> Cells { get; } = new();
    public PreviewCellViewModel? this[string key] => Cells.FirstOrDefault(c => c.Key == key);
}

/// <summary>
/// Create from… (spec §9): choose a result (list, document, list and document, message draft),
/// preview with <c>POST /v1/materialize/preview</c>, edit the proposal (title, columns, the first
/// 50 rows, Markdown), fix values that don't fit their column, then create with
/// <c>POST /v1/materialize</c> (the edits sent as <c>preview</c>) and open the result.
/// </summary>
public sealed partial class CreateFromViewModel(MaterializeClient materialize, AppSession session, INavigationService navigation) : ViewModelBase
{
    public const int EditableRows = 50;

    [ObservableProperty] private CreateFromSource? _source;
    [ObservableProperty] private CreateFromStep _step = CreateFromStep.ChooseResult;
    /// <summary><c>list</c>, <c>document</c>, <c>list_and_document</c> or <c>message</c>.</summary>
    [ObservableProperty] private string _target = "list";
    [ObservableProperty] private MaterializePreview? _preview;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _markdown = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private int _mismatchCount;
    [ObservableProperty] private MaterializeResult? _result;

    public static IReadOnlyList<Choice> Targets { get; } =
    [
        new("list", "A list"),
        new("document", "A document"),
        new("list_and_document", "A list and a document"),
        new("message", "A message (draft)"),
    ];

    public ObservableCollection<PreviewFieldViewModel> Fields { get; } = new();
    public ObservableCollection<PreviewRowViewModel> Rows { get; } = new();
    public ObservableCollection<string> Tags { get; } = new();

    public bool HasList => Target is "list" or "list_and_document";
    public bool HasDocument => Target is "document" or "list_and_document";
    public bool IsMessage => Target == "message";
    public bool IsChoosing => Step == CreateFromStep.ChooseResult;
    public bool IsEditing => Step == CreateFromStep.EditPreview;
    public bool CanCreate => IsEditing && MismatchCount == 0 && !string.IsNullOrWhiteSpace(Title);
    public string SourceDescription => Source switch
    {
        null => "",
        { Type: "messages" } s => s.Ids.Count == 1 ? "1 message" : $"{s.Ids.Count} messages",
        { Type: "list" } s => s.Title is { } t ? $"The list “{t}”" : "A list",
        { Type: "rows" } s => $"{s.Ids.Count} rows",
        { Type: "document" } s => s.Title is { } t ? $"The document “{t}”" : "A document",
        { Type: "selection" } => "The selected text",
        _ => "",
    };
    public string MismatchText => MismatchCount == 0 ? "" : $"{MismatchCount} value(s) don't fit their column. Fix them or change the column type.";

    partial void OnTargetChanged(string value)
    {
        OnPropertyChanged(nameof(HasList));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(IsMessage));
    }

    partial void OnStepChanged(CreateFromStep value)
    {
        OnPropertyChanged(nameof(IsChoosing));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(CanCreate));
    }

    partial void OnMismatchCountChanged(int value)
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(MismatchText));
    }

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(CanCreate));

    partial void OnSourceChanged(CreateFromSource? value) => OnPropertyChanged(nameof(SourceDescription));

    public override Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is CreateFromSource source) Start(source);
        return Task.CompletedTask;
    }

    public void Start(CreateFromSource source)
    {
        Source = source;
        Step = CreateFromStep.ChooseResult;
        Target = source.Type is "list" or "rows" ? "document" : "list";
        Preview = null;
        Result = null;
        ErrorMessage = null;
    }

    private MaterializeRequest Request(MaterializeEdits? edits = null) => new()
    {
        Source = new MaterializeSource
        {
            Type = Source!.Type,
            Ids = Source.Type == "selection" ? (Source.Ids.Count > 0 ? Source.Ids.ToList() : null) : Source.Ids.ToList(),
            ListId = Source.ListId,
            Selection = Source.SelectionText is { } text ? new MaterializeSelection { Text = text } : null,
        },
        Target = Target,
        Preview = edits,
    };

    /// <summary>The Free-plan check made before previewing (so the limit is shown up front).</summary>
    private string? LimitProblem()
    {
        var gate = session.Gate;
        if (HasList && gate.Check(Actions.CreateList) is { Allowed: false } l)
            return l.Reason == "limit_reached" && session.Plan is { } p ? $"Free plan: {p.Usage.Lists} of {p.FreeLimits.Lists} lists used — Upgrade to create another." : l.Explanation;
        if (HasDocument && gate.Check(Actions.CreateDocument) is { Allowed: false } d)
            return d.Reason == "limit_reached" && session.Plan is { } p ? $"Free plan: {p.Usage.Documents} of {p.FreeLimits.Documents} documents used — Upgrade to create another." : d.Explanation;
        if (IsMessage && gate.Check(Actions.PostMessage) is { Allowed: false } m) return m.Explanation;
        return null;
    }

    /// <summary>Step 2: asks for a proposal (creates nothing).</summary>
    [RelayCommand]
    public async Task<bool> PreviewAsync()
    {
        if (Source is null) return false;
        if (LimitProblem() is { } problem) { ErrorMessage = problem; return false; }
        MaterializePreview? preview = null;
        var ok = await RunAsync(async () => preview = await materialize.PreviewAsync(Request()));
        if (!ok) return false;
        Load(preview!);
        Step = CreateFromStep.EditPreview;
        return true;
    }

    private void Load(MaterializePreview preview)
    {
        Preview = preview;
        Title = preview.Title;
        Markdown = preview.Markdown ?? "";
        Message = preview.Message ?? (preview.Parts is { Count: > 0 } parts ? string.Join("\n\n", parts) : "");
        Tags.Clear();
        foreach (var t in preview.Tags) Tags.Add(t);
        Fields.Clear();
        foreach (var f in (preview.Fields ?? []).OrderBy(f => f.DisplayOrder))
        {
            var vm = new PreviewFieldViewModel(f);
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PreviewFieldViewModel.Type)) TypeChanged(vm); };
            Fields.Add(vm);
        }
        Rows.Clear();
        var rows = preview.Rows ?? [];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = new PreviewRowViewModel { Index = i, IsEditable = i < EditableRows };
            foreach (var f in Fields)
            {
                var cell = new PreviewCellViewModel
                {
                    Key = f.Key,
                    Text = rows[i].TryGetValue(f.Key, out var v) ? FieldValues.EditText(f.Field, v) : "",
                };
                cell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PreviewCellViewModel.Text)) Revalidate(); };
                row.Cells.Add(cell);
            }
            Rows.Add(row);
        }
        Revalidate();
    }

    /// <summary>Flags values that don't fit their (possibly changed) column type.</summary>
    public int Revalidate()
    {
        var count = 0;
        foreach (var row in Rows)
            foreach (var cell in row.Cells)
            {
                var field = Fields.FirstOrDefault(f => f.Key == cell.Key);
                var draft = field?.ToField(0);
                cell.Error = draft is null ? null : FieldValues.Parse(draft, cell.Text).Error;
                if (cell.Error is not null) count++;
            }
        MismatchCount = count;
        return count;
    }

    /// <summary>A column changed type: a select gets its options from the values in the column, then everything is re-checked.</summary>
    private void TypeChanged(PreviewFieldViewModel field)
    {
        if (FieldTypes.HasOptions(field.Type) && field.Type != FieldTypes.Priority && field.Field.Options is not { Count: > 0 })
        {
            var values = Rows.Select(r => r[field.Key]?.Text.Trim() ?? "")
                .SelectMany(t => field.Type == FieldTypes.Multiselect ? t.Split(',', StringSplitOptions.TrimEntries) : [t])
                .Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToList();
            var keys = new List<string>();
            field.Field.Options = values.Select(v =>
            {
                var key = FieldKeys.Derive(v, keys);
                keys.Add(key);
                return new FieldOption { Value = key, Label = v.Length > 200 ? v[..200] : v };
            }).ToList();
        }
        Revalidate();
    }

    [RelayCommand]
    public void Back()
    {
        Step = CreateFromStep.ChooseResult;
        ErrorMessage = null;
    }

    public PreviewFieldViewModel? Field(string key) => Fields.FirstOrDefault(f => f.Key == key);

    [RelayCommand]
    public void RemoveField(PreviewFieldViewModel field)
    {
        Fields.Remove(field);
        foreach (var row in Rows)
            if (row[field.Key] is { } c) row.Cells.Remove(c);
        Revalidate();
    }

    /// <summary>Adds an empty column.</summary>
    public PreviewFieldViewModel AddColumn(string label, string type = FieldTypes.Text)
    {
        var key = FieldKeys.Derive(label, Fields.Select(f => f.Key));
        var vm = new PreviewFieldViewModel(new Field { Key = key, Label = label.Trim(), Type = type, DisplayOrder = Fields.Count });
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PreviewFieldViewModel.Type)) TypeChanged(vm); };
        Fields.Add(vm);
        foreach (var row in Rows)
        {
            var cell = new PreviewCellViewModel { Key = key };
            cell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PreviewCellViewModel.Text)) Revalidate(); };
            row.Cells.Add(cell);
        }
        Revalidate();
        return vm;
    }

    [RelayCommand]
    private void AddColumnDefault() => AddColumn("Column " + (Fields.Count + 1));

    /// <summary>The edited proposal as <c>preview</c>.</summary>
    public MaterializeEdits BuildEdits()
    {
        var edits = new MaterializeEdits { Title = Title.Trim(), Tags = Tags.ToList() };
        if (HasList)
        {
            var fields = Fields.Select((f, i) => f.ToField(i)).ToList();
            edits.Fields = fields;
            var original = Preview?.Rows ?? [];
            edits.Rows = Rows.Select(r =>
            {
                var data = new Dictionary<string, JsonElement>();
                foreach (var f in fields)
                {
                    if (r.IsEditable)
                    {
                        if (r[f.Key] is { } cell && FieldValues.Parse(f, cell.Text) is { Ok: true, Value: { } v }) data[f.Key] = v;
                    }
                    else if (r.Index < original.Count && original[r.Index].TryGetValue(f.Key, out var raw))
                    {
                        // Rows past the first 50 are sent as they were proposed.
                        data[f.Key] = raw;
                    }
                }
                return data;
            }).ToList();
        }
        if (HasDocument) edits.Markdown = Markdown;
        if (IsMessage) edits.Message = Message;
        return edits;
    }

    /// <summary>Creates the result and opens it (a message lands in Drafts).</summary>
    [RelayCommand]
    public async Task<MaterializeResult?> CreateAsync()
    {
        if (Source is null || !IsEditing) return null;
        if (string.IsNullOrWhiteSpace(Title)) { ErrorMessage = "Give it a title."; return null; }
        if (HasList && Revalidate() > 0) { ErrorMessage = MismatchText; return null; }
        if (HasList && FieldKeys.Check(Fields.Select(f => f.Key)) is { Count: > 0 } keyErrors) { ErrorMessage = keyErrors[0]; return null; }
        if (LimitProblem() is { } problem) { ErrorMessage = problem; return null; }
        MaterializeResult? result = null;
        var ok = await RunAsync(async () => result = await materialize.CreateAsync(Request(BuildEdits())));
        if (!ok) return null;
        Result = result;
        _ = session.RefreshCapabilitiesAsync();
        if (result!.ListId is { } listId) navigation.NavigateTo(Pages.ListDetail, listId);
        else if (result.DocumentId is { } docId) navigation.NavigateTo(Pages.DocumentEditor, new AppRoute.DocumentById(docId));
        else navigation.NavigateTo(Pages.Drafts);
        return result;
    }

    [RelayCommand]
    private void ChooseTarget(string target) => Target = target;
}
