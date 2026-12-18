using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Lists;

// ── Kanban ──

public sealed partial class KanbanColumnViewModel : ObservableObject
{
    /// <summary>The option value, or null for the "No value" column.</summary>
    public string? Value { get; init; }
    public required string Label { get; init; }
    public string? Color { get; init; }
    public ObservableCollection<RowViewModel> Cards { get; } = new();
    [ObservableProperty] private long _total;
    [ObservableProperty] private bool _hasMore;
    internal string? NextCursor { get; set; }
}

/// <summary>
/// Kanban (spec §8.5): columns from a select/priority field; each column is its own filtered,
/// paged request with <c>include=total</c> (no group_by counts, G41). Moving a card between
/// columns updates the field; within a column it changes the position.
/// </summary>
public sealed partial class KanbanViewModel(ListDetailViewModel owner) : ObservableObject
{
    public const int PageSize = 25;

    public ObservableCollection<KanbanColumnViewModel> Columns { get; } = new();

    public Field? GroupField => owner.Fields.FirstOrDefault(f => f.Key == owner.CurrentView?.Config.KanbanField)
                                ?? owner.Fields.FirstOrDefault(f => f.Type is FieldTypes.Select or FieldTypes.Priority);

    public string? FieldKey => GroupField?.Key;

    private RowsQuery ColumnQuery(KanbanColumnViewModel column, string? cursor)
    {
        var field = GroupField!;
        var condition = column.Value is null
            ? RuleConditionNode.Of(field.Key, RuleOps.Empty)
            : RuleConditionNode.Of(field.Key, RuleOps.Eq, column.Value);
        return owner.BaseQuery() with
        {
            Limit = PageSize,
            Filter = RuleGroups.And(owner.AppliedFilter, RuleGroupNode.AllOf(condition)),
            Cursor = cursor,
            IncludeTotal = cursor is null,
            SortField = owner.SortField ?? "position",
        };
    }

    public async Task LoadAsync()
    {
        Columns.Clear();
        if (GroupField is not { } field) return;
        var order = owner.CurrentView?.Config.ColumnOrder ?? [];
        var options = FieldTypes.OptionsOf(field)
            .OrderBy(o => order.IndexOf(o.Value) is var i && i >= 0 ? i : int.MaxValue).ToList();
        foreach (var o in options) Columns.Add(new KanbanColumnViewModel { Value = o.Value, Label = o.Label, Color = o.Color });
        Columns.Add(new KanbanColumnViewModel { Value = null, Label = "No " + field.Label.ToLower(CultureInfo.CurrentCulture) });
        await Task.WhenAll(Columns.Select(c => LoadColumnAsync(c, null)));
    }

    private async Task LoadColumnAsync(KanbanColumnViewModel column, string? cursor)
    {
        var page = await owner.Lists.GetRowsAsync(owner.ListId, ColumnQuery(column, cursor));
        owner.Dispatcher.Post(() =>
        {
            if (cursor is null) { column.Cards.Clear(); column.Total = page.PageInfo.Total ?? page.Data.Count; }
            foreach (var r in page.Data) column.Cards.Add(new RowViewModel(r, owner.Fields.ToList()));
            column.HasMore = page.PageInfo.HasMore;
            column.NextCursor = page.PageInfo.NextCursor;
        });
    }

    [RelayCommand]
    public Task LoadMoreAsync(KanbanColumnViewModel column) =>
        column.HasMore ? LoadColumnAsync(column, column.NextCursor) : Task.CompletedTask;

    public KanbanColumnViewModel? ColumnOf(RowViewModel card) => Columns.FirstOrDefault(c => c.Cards.Contains(card));

    /// <summary>
    /// Drops a card in a column (and before <paramref name="before"/>, if given). Another column
    /// sets the field; a position is saved with <c>PUT …/position</c>.
    /// </summary>
    public async Task<bool> MoveCardAsync(RowViewModel card, KanbanColumnViewModel to, RowViewModel? before = null)
    {
        var from = ColumnOf(card);
        if (GroupField is not { } field || from is null) return false;
        if (from != to)
        {
            var saved = await owner.SaveChangesAsync(card, new Dictionary<string, JsonElement>
            {
                [field.Key] = to.Value is null ? JsonValues.Null : JsonValues.From(to.Value),
            });
            if (!saved) return false;
            from.Cards.Remove(card);
            from.Total = Math.Max(0, from.Total - 1);
            to.Total++;
            to.Cards.Insert(before is null ? to.Cards.Count : Math.Max(0, to.Cards.IndexOf(before)), card);
        }
        else if (before is not null && before != card)
        {
            from.Cards.Move(from.Cards.IndexOf(card), Math.Max(0, from.Cards.IndexOf(before) - (from.Cards.IndexOf(card) < from.Cards.IndexOf(before) ? 1 : 0)));
        }
        if (before is not null && before != card)
        {
            try
            {
                var moved = await owner.Lists.MoveRowAsync(owner.ListId, card.Id, null, before.Id, card.Version);
                if (moved.Row is { } row)
                {
                    owner.NoteVersion(row);
                    card.Apply(row);
                }
            }
            catch (ApiException e)
            {
                owner.ErrorMessage = e.Message;
                return false;
            }
        }
        return true;
    }
}

// ── Calendar ──

public sealed partial class CalendarDayViewModel : ObservableObject
{
    public required DateOnly Date { get; init; }
    public required bool IsCurrentMonth { get; init; }
    public bool IsToday { get; init; }
    public string DayText => Date.Day.ToString(CultureInfo.CurrentCulture);
    public ObservableCollection<RowViewModel> Items { get; } = new();
}

/// <summary>
/// Calendar (spec §8.5): a month grid by a date or datetime field; each month is one filtered
/// request (paged through). Dragging a card to another day reschedules it (datetimes keep their time).
/// </summary>
public sealed partial class CalendarViewModel : ObservableObject
{
    private readonly ListDetailViewModel _owner;
    private readonly TimeProvider _time;

    public CalendarViewModel(ListDetailViewModel owner, TimeProvider time)
    {
        _owner = owner;
        _time = time;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        _month = new DateOnly(today.Year, today.Month, 1);
    }

    [ObservableProperty] private DateOnly _month;

    public string MonthText => Month.ToString("MMMM yyyy", CultureInfo.CurrentCulture);

    public ObservableCollection<CalendarDayViewModel> Days { get; } = new();

    public IReadOnlyList<string> WeekdayNames { get; } =
        Enumerable.Range(0, 7).Select(i => CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[((int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + i) % 7]).ToList();

    public Field? DateField => _owner.Fields.FirstOrDefault(f => f.Key == _owner.CurrentView?.Config.DateField)
                               ?? _owner.Fields.FirstOrDefault(f => f.Type is FieldTypes.Date or FieldTypes.DateTime);

    partial void OnMonthChanged(DateOnly value) => OnPropertyChanged(nameof(MonthText));

    public CalendarDayViewModel? Day(DateOnly date) => Days.FirstOrDefault(d => d.Date == date);

    public async Task LoadAsync()
    {
        var first = Month;
        var offset = ((int)first.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var start = first.AddDays(-offset);
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        Days.Clear();
        for (var i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            Days.Add(new CalendarDayViewModel { Date = d, IsCurrentMonth = d.Month == first.Month, IsToday = d == today });
        }
        if (DateField is not { } field) return;
        var end = start.AddDays(42);
        var range = RuleGroupNode.AllOf(
            RuleConditionNode.Of(field.Key, RuleOps.Gte, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            RuleConditionNode.Of(field.Key, RuleOps.Lt, end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        string? cursor = null;
        var rows = new List<ListRow>();
        do
        {
            var page = await _owner.Lists.GetRowsAsync(_owner.ListId, _owner.BaseQuery() with
            {
                Limit = 100,
                Cursor = cursor,
                Filter = RuleGroups.And(_owner.AppliedFilter, range),
                SortField = field.Key,
            });
            rows.AddRange(page.Data);
            cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        } while (cursor is not null && rows.Count < 2000);
        foreach (var r in rows)
            if (DateOf(field, r.Data.TryGetValue(field.Key, out var v) ? v : null) is { } date && Day(date) is { } day)
                day.Items.Add(new RowViewModel(r, _owner.Fields.ToList()));
    }

    private static DateOnly? DateOf(Field field, JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.String } v) return null;
        var s = v.GetString()!;
        if (field.Type == FieldTypes.DateTime)
            return FieldValues.ParseDateTime(s) is { } dt ? DateOnly.FromDateTime(dt.ToLocalTime().DateTime) : null;
        return DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    [RelayCommand]
    public async Task NextMonthAsync() { Month = Month.AddMonths(1); await LoadAsync(); }

    [RelayCommand]
    public async Task PreviousMonthAsync() { Month = Month.AddMonths(-1); await LoadAsync(); }

    [RelayCommand]
    public async Task TodayAsync()
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        Month = new DateOnly(today.Year, today.Month, 1);
        await LoadAsync();
    }

    public async Task GoToMonthAsync(int year, int month)
    {
        Month = new DateOnly(year, month, 1);
        await LoadAsync();
    }

    /// <summary>Moves a card to another day (drag to reschedule).</summary>
    public async Task<bool> RescheduleAsync(RowViewModel row, DateOnly date)
    {
        if (DateField is not { } field) return false;
        string value;
        if (field.Type == FieldTypes.DateTime)
        {
            var existing = row.ValueOf(field.Key) is { ValueKind: JsonValueKind.String } v ? FieldValues.ParseDateTime(v.GetString()!) : null;
            var time = existing?.TimeOfDay ?? TimeSpan.FromHours(9);
            var tz = existing?.Offset ?? _time.GetLocalNow().Offset;
            value = FieldValues.FormatDateTime(new DateTimeOffset(date.ToDateTime(TimeOnly.FromTimeSpan(time)), tz));
        }
        else value = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var saved = await _owner.SaveChangesAsync(row, new Dictionary<string, JsonElement> { [field.Key] = JsonValues.From(value) });
        if (!saved) return false;
        foreach (var d in Days) d.Items.Remove(row);
        Day(date)?.Items.Add(row);
        return true;
    }
}

// ── Gallery ──

public sealed partial class GalleryCardViewModel : ObservableObject
{
    public required RowViewModel Row { get; init; }
    public string Title => Row.Title;
    public string? CoverMediaId { get; init; }
    [ObservableProperty] private string? _coverUrl;
    public bool HasCover => CoverMediaId is not null;
}

/// <summary>Gallery (spec §8.5): a card grid using an image field as the cover.</summary>
public sealed partial class GalleryViewModel(ListDetailViewModel owner) : ObservableObject
{
    public ObservableCollection<GalleryCardViewModel> Cards { get; } = new();

    public Field? CoverField => owner.Fields.FirstOrDefault(f => f.Key == owner.CurrentView?.Config.CoverField)
                                ?? owner.Fields.FirstOrDefault(f => f.Type == FieldTypes.Image);

    public async Task LoadAsync()
    {
        Cards.Clear();
        var cover = CoverField;
        foreach (var row in owner.Rows)
        {
            var media = cover is null ? null : row.ValueOf(cover.Key) switch
            {
                { ValueKind: JsonValueKind.String } s => s.GetString(),
                { ValueKind: JsonValueKind.Array } a when a.GetArrayLength() > 0 => a[0].GetString(),
                _ => null,
            };
            Cards.Add(new GalleryCardViewModel { Row = row, CoverMediaId = media });
        }
        // Signed URLs last an hour: read the media objects rather than caching URLs.
        foreach (var card in Cards.Where(c => c.CoverMediaId is not null).ToList())
        {
            try
            {
                var m = await owner.Media.GetAsync(card.CoverMediaId!);
                card.CoverUrl = m.PreviewUrl ?? m.Url;
            }
            catch (ApiException) { }
        }
    }
}

// ── Tree ──

public sealed partial class TreeNodeViewModel : ObservableObject
{
    public required RowViewModel Row { get; init; }
    public string Title => Row.Title;
    public ObservableCollection<TreeNodeViewModel> Children { get; } = new();
    [ObservableProperty] private bool _isExpanded = true;
}

/// <summary>Tree (spec §8.5): a hierarchy from a link-to-row field pointing at this list; drag to re-parent.</summary>
public sealed partial class TreeViewModel(ListDetailViewModel owner) : ObservableObject
{
    public const int MaxRows = 5000;

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = new();

    public Field? ParentField => owner.Fields.FirstOrDefault(f => f.Key == owner.CurrentView?.Config.ParentField)
                                 ?? owner.Fields.FirstOrDefault(f => f.Type == FieldTypes.ListRef && f.Validation?.ListId == owner.ListId);

    public async Task LoadAsync()
    {
        var rows = new List<ListRow>();
        string? cursor = null;
        do
        {
            var page = await owner.Lists.GetRowsAsync(owner.ListId, owner.BaseQuery() with { Limit = 100, Cursor = cursor, SortField = owner.SortField ?? "position" });
            rows.AddRange(page.Data);
            cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        } while (cursor is not null && rows.Count < MaxRows);
        Build(rows);
    }

    private void Build(List<ListRow> rows)
    {
        Roots.Clear();
        var fields = owner.Fields.ToList();
        var nodes = rows.ToDictionary(r => r.Id, r => new TreeNodeViewModel { Row = new RowViewModel(r, fields) });
        var parentKey = ParentField?.Key;
        foreach (var r in rows)
        {
            var parentId = parentKey is not null && r.Data.TryGetValue(parentKey, out var p)
                ? p.ValueKind == JsonValueKind.String ? p.GetString() : p.ValueKind == JsonValueKind.Array && p.GetArrayLength() > 0 ? p[0].GetString() : null
                : null;
            if (parentId is not null && parentId != r.Id && nodes.TryGetValue(parentId, out var parent) && !IsAncestor(nodes, r.Id, parentId, parentKey!))
                parent.Children.Add(nodes[r.Id]);
            else
                Roots.Add(nodes[r.Id]);
        }
    }

    private static bool IsAncestor(Dictionary<string, TreeNodeViewModel> nodes, string id, string start, string parentKey)
    {
        var seen = new HashSet<string>();
        var current = start;
        while (current is not null && seen.Add(current))
        {
            if (current == id) return true;
            current = nodes.TryGetValue(current, out var n) && n.Row.ValueOf(parentKey) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
        }
        return false;
    }

    public TreeNodeViewModel? Find(string rowId) => Flatten(Roots).FirstOrDefault(n => n.Row.Id == rowId);

    private static IEnumerable<TreeNodeViewModel> Flatten(IEnumerable<TreeNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    /// <summary>Moves a node under another (null = top level) by setting the parent field.</summary>
    public async Task<bool> ReparentAsync(TreeNodeViewModel node, TreeNodeViewModel? newParent)
    {
        if (ParentField is not { } field) return false;
        if (newParent is not null && (newParent == node || Flatten(node.Children).Contains(newParent)))
        {
            owner.ErrorMessage = "A row can't go under itself or one of its children.";
            return false;
        }
        var value = newParent is null ? JsonValues.Null
            : field.Validation?.Multiple == true ? JsonValues.From(new[] { newParent.Row.Id }) : JsonValues.From(newParent.Row.Id);
        if (!await owner.SaveChangesAsync(node.Row, new Dictionary<string, JsonElement> { [field.Key] = value })) return false;
        await LoadAsync();
        return true;
    }
}
