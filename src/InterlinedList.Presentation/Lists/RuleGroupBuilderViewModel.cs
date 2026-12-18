using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

/// <summary>A field the rule builder can reference.</summary>
public sealed record RuleFieldChoice(string Key, string Label, string Type, IReadOnlyList<FieldOption> Options)
{
    public override string ToString() => Label;
}

/// <summary>
/// The shared rule-group builder (spec §11): all/any groups, nested up to 8 levels, the 12
/// operators. Used for field visibility rules and view/row filters.
/// </summary>
public sealed partial class RuleGroupBuilderViewModel : ObservableObject
{
    private List<Field> _fields = new();

    public RuleGroupBuilderViewModel(IEnumerable<Field>? fields = null)
    {
        Root = new RuleGroupItemViewModel(this, null);
        SetFields(fields ?? []);
    }

    public ObservableCollection<RuleFieldChoice> Fields { get; } = new();

    public RuleGroupItemViewModel Root { get; private set; }

    public IReadOnlyList<string> Operators => RuleOps.All;

    public bool IsEmpty => Root.Items.Count == 0;

    /// <summary>Raised when anything in the tree changes.</summary>
    public event EventHandler? Changed;

    internal void RaiseChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetFields(IEnumerable<Field> fields)
    {
        _fields = fields.Where(f => f.ArchivedAt is null).ToList();
        Fields.Clear();
        foreach (var f in _fields) Fields.Add(new RuleFieldChoice(f.Key, f.Label, f.Type, FieldTypes.OptionsOf(f)));
    }

    internal Field? FieldOf(string? key) => _fields.FirstOrDefault(f => f.Key == key);

    public void Clear()
    {
        Root = new RuleGroupItemViewModel(this, null);
        OnPropertyChanged(nameof(Root));
        RaiseChanged();
    }

    public void Load(RuleGroupNode? node)
    {
        Root = new RuleGroupItemViewModel(this, null);
        if (node is not null) Root.Load(node);
        OnPropertyChanged(nameof(Root));
        RaiseChanged();
    }

    public void Load(RuleGroup? group) => Load(RuleGroups.FromModel(group));

    /// <summary>The rule group, or null when there are no rules. Incomplete conditions are skipped.</summary>
    public RuleGroupNode? Build() => Root.Build() is { Items.Count: > 0 } g ? g : null;

    public RuleGroup? BuildModel() => Build() is { } g ? RuleGroups.ToModel(g) : null;

    /// <summary>Null when every condition is complete; otherwise what's missing.</summary>
    public string? Validate()
    {
        foreach (var c in Root.Conditions())
        {
            if (string.IsNullOrEmpty(c.FieldKey)) return "Choose a field for every rule.";
            if (c.NeedsValue && string.IsNullOrWhiteSpace(c.ValueText)) return $"Enter a value for “{c.FieldLabel}”.";
        }
        return null;
    }

    /// <summary>A readable summary, e.g. "Status is Done and Due is at least 2027-01-01".</summary>
    public string Summary => Root.Describe(top: true);

    // ── Convenience for code and tests ──

    public RuleConditionItemViewModel AddCondition(string fieldKey, string op, string? value = null, RuleGroupItemViewModel? group = null)
    {
        var c = (group ?? Root).AddConditionItem();
        c.FieldKey = fieldKey;
        c.Op = op;
        c.ValueText = value;
        return c;
    }
}

public abstract partial class RuleItemViewModel : ObservableObject
{
    protected RuleItemViewModel(RuleGroupBuilderViewModel owner, RuleGroupItemViewModel? parent)
    {
        Owner = owner;
        Parent = parent;
    }

    public RuleGroupBuilderViewModel Owner { get; }
    public RuleGroupItemViewModel? Parent { get; }

    /// <summary>1 for the top group.</summary>
    public int Depth => Parent is null ? 1 : Parent.Depth + 1;

    [RelayCommand]
    private void Remove() => Parent?.RemoveItem(this);
}

public sealed partial class RuleGroupItemViewModel : RuleItemViewModel
{
    public RuleGroupItemViewModel(RuleGroupBuilderViewModel owner, RuleGroupItemViewModel? parent) : base(owner, parent)
    {
        Items.CollectionChanged += (_, _) => Owner.RaiseChanged();
    }

    [ObservableProperty] private bool _isAny;

    public ObservableCollection<RuleItemViewModel> Items { get; } = new();

    /// <summary>0 = all, 1 = any (for a ComboBox).</summary>
    public int MatchIndex
    {
        get => IsAny ? 1 : 0;
        set => IsAny = value == 1;
    }

    public bool CanAddGroup => Depth < RuleGroups.MaxDepth;

    partial void OnIsAnyChanged(bool value)
    {
        OnPropertyChanged(nameof(MatchIndex));
        Owner.RaiseChanged();
    }

    [RelayCommand]
    private void AddCondition() => AddConditionItem();

    [RelayCommand(CanExecute = nameof(CanAddGroup))]
    private void AddGroup() => AddGroupItem();

    public RuleConditionItemViewModel AddConditionItem()
    {
        var c = new RuleConditionItemViewModel(Owner, this) { FieldKey = Owner.Fields.FirstOrDefault()?.Key };
        Items.Add(c);
        return c;
    }

    public RuleGroupItemViewModel AddGroupItem()
    {
        if (!CanAddGroup) throw new InvalidOperationException($"Rules nest at most {RuleGroups.MaxDepth} levels.");
        var g = new RuleGroupItemViewModel(Owner, this);
        Items.Add(g);
        return g;
    }

    internal void RemoveItem(RuleItemViewModel item) => Items.Remove(item);

    internal void Load(RuleGroupNode node)
    {
        IsAny = node.Any;
        foreach (var item in node.Items)
        {
            switch (item)
            {
                case RuleGroupNode g when CanAddGroup:
                    AddGroupItem().Load(g);
                    break;
                case RuleConditionNode c:
                    var vm = new RuleConditionItemViewModel(Owner, this) { FieldKey = c.Field, Op = c.Op };
                    vm.SetValue(c.Value);
                    Items.Add(vm);
                    break;
            }
        }
    }

    internal RuleGroupNode Build()
    {
        var items = new List<RuleNode>();
        foreach (var item in Items)
        {
            switch (item)
            {
                case RuleGroupItemViewModel g when g.Build() is { Items.Count: > 0 } built:
                    items.Add(built);
                    break;
                case RuleConditionItemViewModel c when c.Build() is { } cond:
                    items.Add(cond);
                    break;
            }
        }
        return new RuleGroupNode(IsAny, items);
    }

    internal IEnumerable<RuleConditionItemViewModel> Conditions() =>
        Items.SelectMany(i => i is RuleGroupItemViewModel g ? g.Conditions() : [(RuleConditionItemViewModel)i]);

    internal string Describe(bool top = false)
    {
        var parts = Items.Select(i => i is RuleGroupItemViewModel g ? "(" + g.Describe() + ")" : ((RuleConditionItemViewModel)i).Describe())
            .Where(s => s.Length > 0 && s != "()").ToList();
        if (parts.Count == 0) return top ? "All rows" : "";
        return string.Join(IsAny ? " or " : " and ", parts);
    }
}

public sealed partial class RuleConditionItemViewModel : RuleItemViewModel
{
    public RuleConditionItemViewModel(RuleGroupBuilderViewModel owner, RuleGroupItemViewModel parent) : base(owner, parent) { }

    [ObservableProperty] private string? _fieldKey;
    [ObservableProperty] private string _op = RuleOps.Eq;
    /// <summary>The value as typed; for in/nin, a comma-separated list.</summary>
    [ObservableProperty] private string? _valueText;

    public bool NeedsValue => RuleOps.NeedsValue(Op);

    /// <summary>The operators with readable labels, for a picker.</summary>
    public static IReadOnlyList<Choice> OpChoices { get; } = RuleOps.All.Select(o => new Choice(o, RuleOps.Label(o))).ToList();

    /// <summary>Picker binding for <see cref="FieldKey"/>.</summary>
    public RuleFieldChoice? SelectedField
    {
        get => Owner.Fields.FirstOrDefault(f => f.Key == FieldKey);
        set => FieldKey = value?.Key;
    }

    /// <summary>Picker binding for <see cref="Op"/>.</summary>
    public Choice? SelectedOpChoice
    {
        get => OpChoices.FirstOrDefault(c => c.Id == Op);
        set { if (value?.Id is { } op) Op = op; }
    }

    public string FieldLabel => Owner.FieldOf(FieldKey)?.Label ?? FieldKey ?? "";

    /// <summary>Option choices for select/multiselect/priority fields (value pickers).</summary>
    public IReadOnlyList<FieldOption> ValueOptions => Owner.FieldOf(FieldKey) is { } f ? FieldTypes.OptionsOf(f) : [];

    public bool HasValueOptions => ValueOptions.Count > 0;

    partial void OnFieldKeyChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedField));
        OnPropertyChanged(nameof(FieldLabel));
        OnPropertyChanged(nameof(ValueOptions));
        OnPropertyChanged(nameof(HasValueOptions));
        Owner.RaiseChanged();
    }

    partial void OnOpChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedOpChoice));
        OnPropertyChanged(nameof(NeedsValue));
        Owner.RaiseChanged();
    }

    partial void OnValueTextChanged(string? value) => Owner.RaiseChanged();

    internal void SetValue(JsonElement? value)
    {
        if (value is not { } v || JsonValues.IsEmpty(v)) { ValueText = null; return; }
        var field = Owner.FieldOf(FieldKey);
        string Text(JsonElement e) => field is not null && FieldTypes.HasOptions(field.Type) ? JsonValues.Text(e) : field is not null ? FieldValues.EditText(field, e) : JsonValues.Text(e);
        ValueText = v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(Text)) : Text(v);
    }

    /// <summary>The typed value for the condition: numbers for numeric fields, booleans for yes/no, option values for selects.</summary>
    internal JsonElement? TypedValue()
    {
        if (!NeedsValue) return null;
        var field = Owner.FieldOf(FieldKey);
        if (RuleOps.TakesList(Op))
        {
            var parts = (ValueText ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return JsonValues.From(parts.Select(p => One(field, p)).ToList());
        }
        return One(field, (ValueText ?? "").Trim());
    }

    private static JsonElement One(Field? field, string text)
    {
        if (field is null) return JsonValues.From(text);
        // Multi-value fields compare one option at a time.
        var single = field.Type == FieldTypes.Multiselect ? new Field { Key = field.Key, Label = field.Label, Type = FieldTypes.Select, Options = field.Options } : field;
        if (FieldTypes.IsText(field.Type) || field.Type is FieldTypes.Date or FieldTypes.DateTime or FieldTypes.User or FieldTypes.ListRef or FieldTypes.Image or FieldTypes.File)
            return JsonValues.From(text);
        return FieldValues.Parse(single, text) is { Ok: true, Value: { } v } ? v : JsonValues.From(text);
    }

    internal RuleConditionNode? Build()
    {
        if (string.IsNullOrEmpty(FieldKey)) return null;
        if (NeedsValue && string.IsNullOrWhiteSpace(ValueText)) return null;
        return new RuleConditionNode(FieldKey, Op, TypedValue());
    }

    internal string Describe()
    {
        if (string.IsNullOrEmpty(FieldKey)) return "";
        var value = NeedsValue ? " " + (ValueText ?? "…") : "";
        return $"{FieldLabel} {RuleOps.Label(Op)}{value}";
    }
}
