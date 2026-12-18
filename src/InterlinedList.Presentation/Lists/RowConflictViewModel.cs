using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

public enum ConflictChoice { KeepMine, TakeTheirs, Merge }

/// <summary>One field changed on both sides: base (what I started from), mine and theirs.</summary>
public sealed partial class FieldConflictViewModel : ObservableObject
{
    public FieldConflictViewModel(Field field, RowConflict conflict)
    {
        Field = field;
        Conflict = conflict;
        _mergedText = CanMerge
            ? string.Join(field.Type == FieldTypes.Text ? " " : "\n", new[] { TheirsText, MineText }.Where(t => t.Length > 0))
            : MineText;
    }

    public Field Field { get; }
    public RowConflict Conflict { get; }
    public string Key => Field.Key;
    public string Label => Field.Label;
    public string BaseText => FieldValues.Format(Field, Conflict.Base);
    public string MineText => FieldValues.Format(Field, Conflict.Mine);
    public string TheirsText => FieldValues.Format(Field, Conflict.Theirs);

    /// <summary>Text fields can be merged side by side.</summary>
    public bool CanMerge => Field.Type is FieldTypes.Text or FieldTypes.Textarea or FieldTypes.Markdown;

    [ObservableProperty] private ConflictChoice _choice = ConflictChoice.KeepMine;
    [ObservableProperty] private string _mergedText;

    public bool KeepMine { get => Choice == ConflictChoice.KeepMine; set { if (value) Choice = ConflictChoice.KeepMine; } }
    public bool TakeTheirs { get => Choice == ConflictChoice.TakeTheirs; set { if (value) Choice = ConflictChoice.TakeTheirs; } }
    public bool Merge { get => Choice == ConflictChoice.Merge; set { if (value) Choice = ConflictChoice.Merge; } }

    partial void OnChoiceChanged(ConflictChoice value)
    {
        OnPropertyChanged(nameof(KeepMine));
        OnPropertyChanged(nameof(TakeTheirs));
        OnPropertyChanged(nameof(Merge));
    }
}

/// <summary>
/// Resolve edit conflict (spec §8.4): for each field changed on both sides choose Keep mine,
/// Take theirs or Merge; non-conflicting changes are kept and re-sent on the current version.
/// </summary>
public sealed partial class RowConflictViewModel : ObservableObject
{
    private readonly IReadOnlyDictionary<string, JsonElement> _mine;

    public RowConflictViewModel(IReadOnlyList<Field> fields, RowViewModel row, IReadOnlyDictionary<string, JsonElement> mine, RowVersionConflict conflict)
    {
        Row = row;
        _mine = mine;
        Current = conflict.Current;
        foreach (var c in conflict.Conflicts ?? [])
        {
            var field = fields.FirstOrDefault(f => f.Key == c.Key) ?? new Field { Key = c.Key, Label = c.Key, Type = FieldTypes.Text };
            Items.Add(new FieldConflictViewModel(field, c));
        }
    }

    public RowViewModel Row { get; }
    public ListRow Current { get; }
    public ObservableCollection<FieldConflictViewModel> Items { get; } = new();

    public FieldConflictViewModel? this[string key] => Items.FirstOrDefault(i => i.Key == key);

    public void ChooseAll(ConflictChoice choice)
    {
        foreach (var i in Items) i.Choice = i.CanMerge || choice != ConflictChoice.Merge ? choice : ConflictChoice.KeepMine;
    }

    /// <summary>The changes and <c>expect</c> to send on <see cref="Current"/>'s version; null error when ready.</summary>
    public string? Build(out Dictionary<string, JsonElement> changes, out Dictionary<string, JsonElement> expect)
    {
        changes = new Dictionary<string, JsonElement>();
        foreach (var (key, value) in _mine)
            if (this[key] is null) changes[key] = value;
        foreach (var item in Items)
        {
            switch (item.Choice)
            {
                case ConflictChoice.KeepMine:
                    changes[item.Key] = item.Conflict.Mine ?? JsonValues.Null;
                    break;
                case ConflictChoice.Merge:
                    var parsed = FieldValues.Parse(item.Field, item.MergedText);
                    if (!parsed.Ok)
                    {
                        expect = new();
                        return $"{item.Label}: {parsed.Error}";
                    }
                    changes[item.Key] = parsed.Value ?? JsonValues.Null;
                    break;
            }
        }
        var current = Current.Data;
        expect = changes.Keys.ToDictionary(k => k, k => current.TryGetValue(k, out var v) ? v : JsonValues.Null);
        return null;
    }
}
