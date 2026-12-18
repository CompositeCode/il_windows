using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

/// <summary>
/// One cell (or one form field): the stored value, the text being edited, and typed accessors
/// for the native editors (CheckBox, NumberBox, CalendarDatePicker, ComboBox, RatingControl).
/// </summary>
public sealed partial class CellViewModel : ObservableObject
{
    public CellViewModel(Field field, JsonElement? value)
    {
        Field = field;
        _value = JsonValues.IsEmpty(value) ? null : value;
        _editText = FieldValues.EditText(field, _value);
    }

    public Field Field { get; private set; }
    public string Key => Field.Key;
    public string Label => Field.Label;
    public string Type => Field.Type;

    [ObservableProperty] private JsonElement? _value;
    [ObservableProperty] private string _editText;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isRequired;
    /// <summary>Someone else is on this cell (presence).</summary>
    [ObservableProperty] private string? _focusedBy;
    /// <summary>The column width (table view), kept in step with the header.</summary>
    [ObservableProperty] private double _width = 160;

    public bool HasFocusedBy => !string.IsNullOrEmpty(FocusedBy);

    partial void OnFocusedByChanged(string? value) => OnPropertyChanged(nameof(HasFocusedBy));

    public string Display => FieldValues.Format(Field, Value);
    public bool HasError => !string.IsNullOrEmpty(Error);
    public string? Placeholder => Field.Placeholder;
    public string? HelpText => Field.HelpText;
    public IReadOnlyList<FieldOption> Options => FieldTypes.OptionsOf(Field);

    /// <summary>The value the edit text parses to (validated); <see cref="Error"/> is set when it doesn't.</summary>
    public FieldValueResult Parse()
    {
        var result = FieldValues.Parse(Field, EditText);
        Error = result.Error;
        return result;
    }

    public bool IsDirty => !JsonValues.Same(FieldValues.Parse(Field, EditText) is { Ok: true } r ? r.Value : JsonValues.String(EditText), Value);

    public event EventHandler? EditTextChanged;

    partial void OnValueChanged(JsonElement? value)
    {
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(NumberValue));
        OnPropertyChanged(nameof(DateValue));
        OnPropertyChanged(nameof(OptionValue));
        OnPropertyChanged(nameof(SelectedOptionItem));
        OnPropertyChanged(nameof(RatingValue));
        OnPropertyChanged(nameof(SelectedOptions));
    }

    partial void OnEditTextChanged(string value)
    {
        if (Error is not null) Error = null;
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(NumberValue));
        OnPropertyChanged(nameof(DateValue));
        OnPropertyChanged(nameof(OptionValue));
        OnPropertyChanged(nameof(SelectedOptionItem));
        OnPropertyChanged(nameof(RatingValue));
        EditTextChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));

    /// <summary>Sets the stored value (after a save or a refresh) and resets the edit text.</summary>
    public void SetValue(JsonElement? value, Field? field = null)
    {
        if (field is not null) Field = field;
        Value = JsonValues.IsEmpty(value) ? null : value;
        EditText = FieldValues.EditText(Field, Value);
        Error = null;
    }

    public void BeginEdit()
    {
        EditText = FieldValues.EditText(Field, Value);
        Error = null;
        IsEditing = true;
    }

    public void CancelEdit()
    {
        EditText = FieldValues.EditText(Field, Value);
        Error = null;
        IsEditing = false;
    }

    // ── Typed accessors for native editors (each writes EditText) ──

    /// <summary>Three-state: true/false/null (empty).</summary>
    public bool? BoolValue
    {
        get => FieldValues.ParseBool(EditText);
        set => EditText = value switch { true => "Yes", false => "No", _ => "" };
    }

    /// <summary>NaN when empty (NumberBox convention).</summary>
    public double NumberValue
    {
        get => double.TryParse(EditText, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d
             : FieldValues.Parse(Field, EditText) is { Ok: true, Value: { ValueKind: JsonValueKind.Number } v } ? v.GetDouble() : double.NaN;
        set => EditText = double.IsNaN(value) ? "" : value.ToString(CultureInfo.InvariantCulture);
    }

    public DateTimeOffset? DateValue
    {
        get => Type == FieldTypes.Date
            ? FieldValues.ParseDate(EditText) is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null
            : FieldValues.ParseDateTime(EditText);
        set
        {
            if (value is not { } v) { EditText = ""; return; }
            if (Type == FieldTypes.Date) { EditText = v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); return; }
            var existing = FieldValues.ParseDateTime(EditText);
            var time = existing?.TimeOfDay ?? TimeSpan.FromHours(9);
            var offset = existing?.Offset ?? DateTimeOffset.Now.Offset;
            EditText = FieldValues.FormatDateTime(new DateTimeOffset(v.Date + time, offset));
        }
    }

    /// <summary>Single select / priority: the option value.</summary>
    public string? OptionValue
    {
        get => FieldValues.Parse(Field, EditText) is { Ok: true, Value: { ValueKind: JsonValueKind.String } v } ? v.GetString() : null;
        set => EditText = value ?? "";
    }

    /// <summary>ComboBox binding for single select / priority.</summary>
    public FieldOption? SelectedOptionItem
    {
        get => Options.FirstOrDefault(o => o.Value == OptionValue);
        set => OptionValue = value?.Value;
    }

    /// <summary>RatingControl: -1 when empty.</summary>
    public double RatingValue
    {
        get => FieldValues.Parse(Field, EditText) is { Ok: true, Value: { ValueKind: JsonValueKind.Number } v } ? v.GetDouble() : -1;
        set => EditText = value < 0 ? "" : ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
    }

    public int RatingMax => (int)(Field.Validation?.Max ?? 5);

    /// <summary>Multi-select: chosen option values.</summary>
    public IReadOnlyList<string> SelectedOptions =>
        Value is { ValueKind: JsonValueKind.Array } arr ? arr.EnumerateArray().Select(JsonValues.Text).ToList() : [];

    public void ToggleOption(string optionValue)
    {
        var current = FieldValues.Parse(Field, EditText) is { Ok: true, Value: { ValueKind: JsonValueKind.Array } a }
            ? a.EnumerateArray().Select(JsonValues.Text).ToList() : new List<string>();
        if (!current.Remove(optionValue)) current.Add(optionValue);
        EditText = string.Join(", ", current);
    }

    public Uri? MapsUri => Type == FieldTypes.Location ? FieldValues.MapsUri(Value) : null;

    public Uri? LinkUri => Type switch
    {
        FieldTypes.Url when Value is { ValueKind: JsonValueKind.String } v && Uri.TryCreate(v.GetString(), UriKind.Absolute, out var u) => u,
        FieldTypes.Email when Value is { ValueKind: JsonValueKind.String } v => new Uri("mailto:" + v.GetString()),
        FieldTypes.Tel when Value is { ValueKind: JsonValueKind.String } v => new Uri("tel:" + v.GetString()!.Replace(" ", "")),
        _ => null,
    };
}

/// <summary>One row in the table, with a cell per visible column.</summary>
public sealed partial class RowViewModel : ObservableObject
{
    private readonly Dictionary<string, CellViewModel> _cells = new(StringComparer.Ordinal);

    public RowViewModel(ListRow row, IReadOnlyList<Field> fields)
    {
        Row = row;
        Rebuild(fields);
    }

    public ListRow Row { get; private set; }
    public string Id => Row.Id;
    public long Version => Row.Version;
    public string Position => Row.Position;
    public IReadOnlyDictionary<string, JsonElement> Data => Row.Data;

    public ObservableCollection<CellViewModel> Cells { get; } = new();

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isHighlighted;
    /// <summary>Who else has this row open (presence), e.g. "Grace".</summary>
    [ObservableProperty] private string? _viewers;

    public bool HasViewers => !string.IsNullOrEmpty(Viewers);

    partial void OnViewersChanged(string? value) => OnPropertyChanged(nameof(HasViewers));

    /// <summary>The first text-like value, for cards and titles.</summary>
    public string Title => Cells.FirstOrDefault(c => FieldTypes.IsText(c.Type) && c.Value is not null)?.Display
                           ?? Cells.FirstOrDefault(c => c.Value is not null)?.Display ?? "Untitled";

    public CellViewModel? Cell(string key) => _cells.GetValueOrDefault(key);

    public JsonElement? ValueOf(string key) => Row.Data.TryGetValue(key, out var v) ? v : null;

    public void Rebuild(IReadOnlyList<Field> fields)
    {
        _cells.Clear();
        Cells.Clear();
        foreach (var f in fields)
        {
            var cell = new CellViewModel(f, ValueOf(f.Key));
            _cells[f.Key] = cell;
            Cells.Add(cell);
        }
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>Takes a newer copy of the row from the server.</summary>
    public void Apply(ListRow row)
    {
        Row = row;
        foreach (var cell in Cells)
            if (!cell.IsEditing) cell.SetValue(ValueOf(cell.Key));
            else cell.Value = ValueOf(cell.Key);
        OnPropertyChanged(nameof(Version));
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(Data));
        OnPropertyChanged(nameof(Title));
    }
}

/// <summary>
/// A form over a row's fields (Add row, row details): honours visibility rules (a field hidden
/// by its rule isn't shown or required) and validates every value before saving.
/// </summary>
public sealed partial class RowFormViewModel : ObservableObject
{
    private readonly List<Field> _fields;
    private readonly RuleEvaluator _evaluator;

    public RowFormViewModel(IReadOnlyList<Field> fields, IReadOnlyDictionary<string, JsonElement>? initial)
    {
        _fields = fields.Where(f => f.ArchivedAt is null).ToList();
        _evaluator = new RuleEvaluator(_fields);
        foreach (var f in _fields.Where(f => !f.Hidden))
        {
            var cell = new CellViewModel(f, initial is not null && initial.TryGetValue(f.Key, out var v) ? v : null);
            cell.EditTextChanged += (_, _) => Recompute();
            Items.Add(cell);
        }
        Recompute();
    }

    public ObservableCollection<CellViewModel> Items { get; } = new();

    [ObservableProperty] private string? _error;

    public CellViewModel? this[string key] => Items.FirstOrDefault(i => i.Key == key);

    /// <summary>Sets a field's text, as typing would.</summary>
    public void Set(string key, string? text)
    {
        if (this[key] is { } cell) cell.EditText = text ?? "";
    }

    /// <summary>What the form's values parse to right now (unparseable values are left out).</summary>
    public Dictionary<string, JsonElement> CurrentData()
    {
        var data = new Dictionary<string, JsonElement>();
        foreach (var item in Items)
            if (FieldValues.Parse(item.Field, item.EditText) is { Ok: true, Value: { } v }) data[item.Key] = v;
        return data;
    }

    /// <summary>Re-evaluates visibility and required flags.</summary>
    public void Recompute()
    {
        var data = CurrentData();
        foreach (var item in Items)
        {
            item.IsVisible = _evaluator.IsVisible(item.Field, data);
            item.IsRequired = _evaluator.IsRequired(item.Field, data);
        }
    }

    /// <summary>
    /// Parses and validates the visible fields. Returns the row data (only non-empty values), or
    /// null with errors set on the fields and <see cref="Error"/>.
    /// </summary>
    public Dictionary<string, JsonElement>? TryBuild()
    {
        Recompute();
        var data = new Dictionary<string, JsonElement>();
        var ok = true;
        foreach (var item in Items)
        {
            if (!item.IsVisible) { item.Error = null; continue; }
            var parsed = item.Parse();
            if (!parsed.Ok) { ok = false; continue; }
            if (parsed.Value is { } v) data[item.Key] = v;
            else if (item.IsRequired) { item.Error = "This field is required."; ok = false; }
        }
        Error = ok ? null : "Fix the highlighted fields.";
        return ok ? data : null;
    }

    /// <summary>The changed keys compared with <paramref name="original"/> (null clears), after <see cref="TryBuild"/>.</summary>
    public Dictionary<string, JsonElement>? TryBuildChanges(IReadOnlyDictionary<string, JsonElement> original)
    {
        var data = TryBuild();
        if (data is null) return null;
        var changes = new Dictionary<string, JsonElement>();
        foreach (var item in Items.Where(i => i.IsVisible))
        {
            var now = data.TryGetValue(item.Key, out var v) ? v : (JsonElement?)null;
            var before = original.TryGetValue(item.Key, out var o) ? o : (JsonElement?)null;
            if (!JsonValues.Same(now, before)) changes[item.Key] = now ?? JsonValues.Null;
        }
        return changes;
    }

    /// <summary>Clears the form back to each field's default.</summary>
    public void Reset(string? currentUserId, DateTimeOffset now)
    {
        foreach (var item in Items) item.SetValue(FieldValues.DefaultFor(item.Field, currentUserId, now));
        Error = null;
        Recompute();
    }
}
