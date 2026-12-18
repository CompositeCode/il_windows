using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

public sealed partial class FieldOptionViewModel : ObservableObject
{
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string? _color;

    public FieldOption ToModel() => new() { Value = Value.Trim(), Label = (Label.Length > 0 ? Label : Value).Trim(), Color = string.IsNullOrWhiteSpace(Color) ? null : Color };
}

/// <summary>
/// One field's editable properties (spec §8.3 field editor): label, key (derived, editable only
/// at creation), type, required/hidden, placeholder, help, default or dynamic default, options,
/// validation and the "Show this field when…" rule.
/// </summary>
public sealed partial class FieldEditorViewModel : ObservableObject
{
    private readonly Field? _original;
    private readonly Func<IEnumerable<string>> _otherKeys;
    private bool _keyEdited;
    private bool _settingKey;

    public FieldEditorViewModel(Field? existing, IEnumerable<Field> siblings, Func<IEnumerable<string>>? otherKeys = null)
    {
        _original = existing is null ? null : IlJson.Deserialize<Field>(IlJson.Serialize(existing));
        var siblingList = siblings.Where(f => f.Key != existing?.Key).ToList();
        _otherKeys = otherKeys ?? (() => siblingList.Select(f => f.Key));
        Visibility = new RuleGroupBuilderViewModel(siblingList);
        if (existing is not null) Load(existing);
        Options.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    public bool IsNew => _original is null;
    public bool KeyEditable => IsNew;
    public Field? Original => _original;
    public string? OriginalKey => _original?.Key;

    public IReadOnlyList<string> TypeChoices => FieldTypes.All;

    /// <summary>The types with readable labels, for a picker.</summary>
    public static IReadOnlyList<Choice> TypeChoiceItems { get; } = FieldTypes.All.Select(t => new Choice(t, FieldTypes.Label(t))).ToList();

    /// <summary>Picker binding for <see cref="Type"/>.</summary>
    public Choice? SelectedTypeChoice
    {
        get => TypeChoiceItems.FirstOrDefault(c => c.Id == Type);
        set { if (value?.Id is { } t) Type = t; }
    }

    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _key = "";
    [ObservableProperty] private string _type = FieldTypes.Text;
    [ObservableProperty] private bool _required;
    [ObservableProperty] private bool _hidden;
    [ObservableProperty] private string? _placeholder;
    [ObservableProperty] private string? _helpText;
    [ObservableProperty] private string? _defaultValueText;
    /// <summary><c>now</c>, <c>today</c>, <c>current_user</c>, or null for a static default.</summary>
    [ObservableProperty] private string? _defaultDynamic;
    [ObservableProperty] private double? _min;
    [ObservableProperty] private double? _max;
    [ObservableProperty] private int? _minLength;
    [ObservableProperty] private int? _maxLength;
    [ObservableProperty] private string? _pattern;
    [ObservableProperty] private bool _integer;
    [ObservableProperty] private bool _multiple;
    [ObservableProperty] private int? _maxSelections;
    [ObservableProperty] private string? _currency;
    [ObservableProperty] private string? _targetListId;
    [ObservableProperty] private bool _hasVisibilityRule;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private long _displayOrder;

    public ObservableCollection<FieldOptionViewModel> Options { get; } = new();

    public RuleGroupBuilderViewModel Visibility { get; }

    public bool ShowOptions => FieldTypes.HasOptions(Type);
    public bool ShowNumberRange => Type is FieldTypes.Number or FieldTypes.Currency or FieldTypes.Rating or FieldTypes.Duration;
    public bool ShowInteger => Type is FieldTypes.Number or FieldTypes.Currency;
    public bool ShowTextLength => Type is FieldTypes.Text or FieldTypes.Textarea or FieldTypes.Markdown;
    public bool ShowMultiple => FieldTypes.SupportsMultiple(Type);
    public bool ShowMaxSelections => Type == FieldTypes.Multiselect || (Multiple && ShowMultiple);
    public bool ShowCurrency => Type == FieldTypes.Currency;
    public bool ShowTarget => Type == FieldTypes.ListRef;
    public IReadOnlyList<string> DynamicDefaultChoices => FieldTypes.DynamicDefaultsFor(Type);
    public bool HasDynamicDefaults => DynamicDefaultChoices.Count > 0;
    public string TypeLabel => FieldTypes.Label(Type);
    public string Summary => $"{Label} · {TypeLabel}{(Required ? " · required" : "")}{(Hidden ? " · hidden" : "")}";

    partial void OnLabelChanged(string value)
    {
        if (IsNew && !_keyEdited)
        {
            _settingKey = true;
            Key = FieldKeys.Derive(value, _otherKeys());
            _settingKey = false;
        }
        OnPropertyChanged(nameof(Summary));
    }

    partial void OnKeyChanged(string value)
    {
        if (!_settingKey) _keyEdited = true;
    }

    partial void OnTypeChanged(string value)
    {
        foreach (var name in new[]
                 {
                     nameof(ShowOptions), nameof(ShowNumberRange), nameof(ShowInteger), nameof(ShowTextLength), nameof(ShowMultiple),
                     nameof(ShowMaxSelections), nameof(ShowCurrency), nameof(ShowTarget), nameof(DynamicDefaultChoices),
                     nameof(HasDynamicDefaults), nameof(TypeLabel), nameof(Summary), nameof(DynamicDefaultOptions), nameof(SelectedTypeChoice),
                 })
            OnPropertyChanged(name);
        if (value == FieldTypes.Priority && Options.Count == 0)
            foreach (var o in FieldTypes.DefaultPriorityOptions) Options.Add(new FieldOptionViewModel { Value = o.Value, Label = o.Label, Color = o.Color });
        if (DefaultDynamic is not null && !DynamicDefaultChoices.Contains(DefaultDynamic)) DefaultDynamic = null;
    }

    partial void OnMultipleChanged(bool value) => OnPropertyChanged(nameof(ShowMaxSelections));
    partial void OnDefaultDynamicChanged(string? value) => OnPropertyChanged(nameof(DynamicDefaultChoice));
    partial void OnMinChanged(double? value) => OnPropertyChanged(nameof(MinBox));
    partial void OnMaxChanged(double? value) => OnPropertyChanged(nameof(MaxBox));
    partial void OnRequiredChanged(bool value) => OnPropertyChanged(nameof(Summary));
    partial void OnHiddenChanged(bool value) => OnPropertyChanged(nameof(Summary));

    [RelayCommand]
    private void AddOption()
    {
        var n = Options.Count + 1;
        Options.Add(new FieldOptionViewModel { Value = "option_" + n, Label = "Option " + n });
    }

    public FieldOptionViewModel AddOption(string value, string? label = null, string? color = null)
    {
        var o = new FieldOptionViewModel { Value = value, Label = label ?? value, Color = color };
        Options.Add(o);
        return o;
    }

    [RelayCommand]
    private void RemoveOption(FieldOptionViewModel option) => Options.Remove(option);

#pragma warning disable MVVMTK0034 // Loading sets the backing fields without change notifications.
    private void Load(Field f)
    {
        _label = f.Label;
        _key = f.Key;
        _keyEdited = true;
        _type = f.Type;
        _required = f.Required;
        _hidden = f.Hidden;
        _placeholder = f.Placeholder;
        _helpText = f.HelpText;
        _defaultDynamic = f.DefaultDynamic;
        _defaultValueText = JsonValues.IsEmpty(f.DefaultValue) ? null : FieldValues.EditText(f, f.DefaultValue);
        _displayOrder = f.DisplayOrder;
        var v = f.Validation;
        _min = v?.Min;
        _max = v?.Max;
        _minLength = (int?)v?.MinLength;
        _maxLength = (int?)v?.MaxLength;
        _pattern = v?.Pattern;
        _integer = v?.Integer ?? false;
        _multiple = v?.Multiple ?? false;
        _maxSelections = (int?)v?.MaxSelections;
        _currency = v?.Currency;
        _targetListId = v?.ListId;
        foreach (var o in f.Options ?? []) Options.Add(new FieldOptionViewModel { Value = o.Value, Label = o.Label, Color = o.Color });
        if (RuleGroups.FromModel(f.Visibility) is { } rule)
        {
            _hasVisibilityRule = true;
            Visibility.Load(rule);
        }
    }
#pragma warning restore MVVMTK0034

    /// <summary>Checks the definition; null when it can be saved.</summary>
    public string? Validate(IEnumerable<string>? otherKeys = null)
    {
        Error = Check(otherKeys ?? _otherKeys());
        return Error;
    }

    private string? Check(IEnumerable<string> otherKeys)
    {
        if (string.IsNullOrWhiteSpace(Label)) return "Give the field a label.";
        if (Label.Trim().Length > FieldKeys.MaxLabelLength) return "Use at most 120 characters for the label.";
        if (!FieldKeys.IsValid(Key)) return "The key must start with a letter and use lowercase letters, digits and _ (up to 63).";
        if (IsNew && otherKeys.Contains(Key)) return $"Another field already uses the key “{Key}”.";
        if (!FieldTypes.All.Contains(Type)) return "Choose a type.";
        if (ShowOptions)
        {
            if (Type != FieldTypes.Priority && Options.Count == 0) return "Add at least one option.";
            var values = Options.Select(o => o.Value.Trim()).ToList();
            if (values.Any(v => v.Length == 0)) return "Every option needs a value.";
            if (values.Distinct().Count() != values.Count) return "Option values must be unique.";
        }
        if (Min is { } lo && Max is { } hi && lo > hi) return "Min must not be more than max.";
        if (MinLength is { } a && MaxLength is { } b && a > b) return "Min length must not be more than max length.";
        if (MaxLength is <= 0) return "Max length must be more than 0.";
        if (ShowCurrency && !string.IsNullOrEmpty(Currency) && (Currency.Length != 3 || !Currency.All(char.IsUpper))) return "Use a three-letter currency code such as USD.";
        if (ShowTarget && string.IsNullOrEmpty(TargetListId)) return "Choose the list this field links to.";
        if (!string.IsNullOrEmpty(Pattern))
        {
            try { _ = new System.Text.RegularExpressions.Regex(Pattern); }
            catch (ArgumentException) { return "The pattern isn't a valid regular expression."; }
        }
        if (HasVisibilityRule && Visibility.Validate() is { } ruleError) return ruleError;
        if (!string.IsNullOrWhiteSpace(DefaultValueText) && DefaultDynamic is null)
        {
            var parsed = FieldValues.Parse(Draft(), DefaultValueText);
            if (!parsed.Ok) return "Default value: " + parsed.Error;
        }
        return null;
    }

    private FieldValidation? BuildValidation()
    {
        var v = new FieldValidation
        {
            Min = ShowNumberRange ? Min : null,
            Max = ShowNumberRange ? Max : null,
            MinLength = ShowTextLength ? MinLength : null,
            MaxLength = ShowTextLength ? MaxLength : null,
            Pattern = ShowTextLength && !string.IsNullOrWhiteSpace(Pattern) ? Pattern : null,
            Integer = ShowInteger && Integer ? true : null,
            Multiple = ShowMultiple && Multiple ? true : null,
            MaxSelections = ShowMaxSelections ? MaxSelections : null,
            Currency = ShowCurrency && !string.IsNullOrWhiteSpace(Currency) ? Currency.Trim().ToUpperInvariant() : null,
            ListId = ShowTarget ? TargetListId : null,
        };
        return v.Min is null && v.Max is null && v.MinLength is null && v.MaxLength is null && v.Pattern is null && v.Integer is null
               && v.Multiple is null && v.MaxSelections is null && v.Currency is null && v.ListId is null ? null : v;
    }

    private Field Draft() => new()
    {
        Key = Key,
        Label = Label.Trim(),
        Type = Type,
        Options = ShowOptions && Options.Count > 0 ? Options.Select(o => o.ToModel()).ToList() : null,
        Validation = BuildValidation(),
    };

    /// <summary>The field definition to send (create, or the full new state of an existing field).</summary>
    public Field ToField(long? displayOrder = null)
    {
        var f = Draft();
        f.Required = Required;
        f.Hidden = Hidden;
        f.Placeholder = string.IsNullOrWhiteSpace(Placeholder) ? null : Placeholder.Trim();
        f.HelpText = string.IsNullOrWhiteSpace(HelpText) ? null : HelpText.Trim();
        f.DefaultDynamic = DefaultDynamic;
        f.DefaultValue = DefaultDynamic is null && !string.IsNullOrWhiteSpace(DefaultValueText) && FieldValues.Parse(f, DefaultValueText) is { Ok: true, Value: { } dv } ? dv : null;
        f.DisplayOrder = displayOrder ?? DisplayOrder;
        f.Visibility = HasVisibilityRule ? Visibility.BuildModel() : null;
        return f;
    }

    /// <summary>The keys that differ from the field as loaded (for <c>PATCH …/fields/{key}</c>; null clears).</summary>
    public Dictionary<string, object?> Changes()
    {
        var now = ToField();
        var changes = new Dictionary<string, object?>();
        if (_original is null) return changes;
        void Diff(string key, object? before, object? after)
        {
            var b = before is null ? "null" : JsonSerializer.Serialize(before, IlJson.Options);
            var a = after is null ? "null" : JsonSerializer.Serialize(after, IlJson.Options);
            if (b != a) changes[key] = after;
        }
        Diff("label", _original.Label, now.Label);
        Diff("type", _original.Type, now.Type);
        Diff("required", _original.Required, now.Required);
        Diff("hidden", _original.Hidden, now.Hidden);
        Diff("placeholder", _original.Placeholder, now.Placeholder);
        Diff("help_text", _original.HelpText, now.HelpText);
        Diff("default_dynamic", _original.DefaultDynamic, now.DefaultDynamic);
        Diff("default_value", JsonValues.IsEmpty(_original.DefaultValue) ? null : _original.DefaultValue, now.DefaultValue);
        Diff("options", _original.Options is { Count: > 0 } ? _original.Options : null, now.Options);
        Diff("validation", _original.Validation, now.Validation);
        Diff("visibility", RuleGroups.FromModel(_original.Visibility) is null ? null : _original.Visibility, now.Visibility);
        return changes;
    }

    /// <summary>Updates the fields the visibility rule can reference (other fields of the list).</summary>
    public void SetSiblings(IEnumerable<Field> siblings) => Visibility.SetFields(siblings.Where(f => f.Key != Key));

    // ── NumberBox bindings (NaN = not set) ──

    public double MinBox { get => Min ?? double.NaN; set => Min = double.IsNaN(value) ? null : value; }
    public double MaxBox { get => Max ?? double.NaN; set => Max = double.IsNaN(value) ? null : value; }
    public double MinLengthBox { get => MinLength ?? double.NaN; set => MinLength = double.IsNaN(value) ? null : (int)value; }
    public double MaxLengthBox { get => MaxLength ?? double.NaN; set => MaxLength = double.IsNaN(value) ? null : (int)value; }
    public double MaxSelectionsBox { get => MaxSelections ?? double.NaN; set => MaxSelections = double.IsNaN(value) ? null : (int)value; }

    /// <summary>Picker binding for the dynamic default ("" = none).</summary>
    public string DynamicDefaultChoice
    {
        get => DefaultDynamic ?? "";
        set => DefaultDynamic = string.IsNullOrEmpty(value) ? null : value;
    }

    public IReadOnlyList<string> DynamicDefaultOptions => ["", .. DynamicDefaultChoices];

    public bool TypeChanged => _original is not null && _original.Type != Type;

    public override string ToString() => Summary;

    internal static string Num(double? d) => d?.ToString(CultureInfo.InvariantCulture) ?? "";
}
