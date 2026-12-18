using System.Globalization;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Lists;

/// <summary>A node of a rule group: a group of nodes, or one condition.</summary>
public abstract record RuleNode;

/// <summary><c>{"all": [...]}</c> (every item matches) or <c>{"any": [...]}</c> (at least one).</summary>
public sealed record RuleGroupNode(bool Any, IReadOnlyList<RuleNode> Items) : RuleNode
{
    public static RuleGroupNode AllOf(params RuleNode[] items) => new(false, items);
    public static RuleGroupNode AnyOf(params RuleNode[] items) => new(true, items);
}

/// <summary><c>{field, op, value?}</c>.</summary>
public sealed record RuleConditionNode(string Field, string Op, JsonElement? Value = null) : RuleNode
{
    public static RuleConditionNode Of(string field, string op, object? value = null) =>
        new(field, op, RuleOps.NeedsValue(op) ? JsonValues.From(value) : null);
}

public sealed class RuleGroupFormatException(string field, string code, string message) : Exception(message)
{
    /// <summary>The offending path, e.g. <c>filter</c> or <c>filter.status</c>.</summary>
    public string Field { get; } = field;
    /// <summary><c>invalid</c>, <c>unknown_field</c>, <c>unknown_op</c> or <c>too_deep</c>.</summary>
    public string Code { get; } = code;
}

/// <summary>
/// Reading, writing and checking rule groups — the shared format of field visibility rules and
/// view/row filters (<c>RuleGroup</c>; nested up to 8 levels).
/// </summary>
public static class RuleGroups
{
    public const int MaxDepth = 8;
    public const int MaxItemsPerGroup = 50;

    public static RuleGroupNode? FromModel(RuleGroup? group)
    {
        if (group is null) return null;
        if (group.All is null && group.Any is null) return null;
        return Parse(JsonValues.From(group));
    }

    public static RuleGroup ToModel(RuleGroupNode node) => IlJson.Deserialize<RuleGroup>(ToJson(node))!;

    /// <summary>Parses a group from JSON. The top level must be a group, not a bare condition.</summary>
    public static RuleGroupNode Parse(JsonElement json) => ParseGroup(json, 1);

    public static RuleGroupNode Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Parse(doc.RootElement);
        }
        catch (JsonException)
        {
            throw new RuleGroupFormatException("filter", "invalid", "The filter isn't valid JSON.");
        }
    }

    private static RuleGroupNode ParseGroup(JsonElement json, int depth)
    {
        if (depth > MaxDepth) throw new RuleGroupFormatException("filter", "too_deep", $"Rules nest at most {MaxDepth} levels.");
        if (json.ValueKind != JsonValueKind.Object)
            throw new RuleGroupFormatException("filter", "invalid", "A rule group must be an object with all or any.");
        var hasAll = json.TryGetProperty("all", out var all) && all.ValueKind != JsonValueKind.Null;
        var hasAny = json.TryGetProperty("any", out var any) && any.ValueKind != JsonValueKind.Null;
        if (hasAll == hasAny)
            throw new RuleGroupFormatException("filter", "invalid", "A rule group has either all or any.");
        var list = hasAll ? all : any;
        if (list.ValueKind != JsonValueKind.Array)
            throw new RuleGroupFormatException("filter", "invalid", "all/any must be an array.");
        if (list.GetArrayLength() > MaxItemsPerGroup)
            throw new RuleGroupFormatException("filter", "invalid", $"A group holds at most {MaxItemsPerGroup} rules.");
        var items = new List<RuleNode>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && (item.TryGetProperty("all", out _) || item.TryGetProperty("any", out _)))
                items.Add(ParseGroup(item, depth + 1));
            else
                items.Add(ParseCondition(item));
        }
        return new RuleGroupNode(hasAny, items);
    }

    private static RuleConditionNode ParseCondition(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("field", out var f) || f.ValueKind != JsonValueKind.String
            || !json.TryGetProperty("op", out var o) || o.ValueKind != JsonValueKind.String)
            throw new RuleGroupFormatException("filter", "invalid", "A rule needs field and op.");
        var op = o.GetString()!;
        var field = f.GetString()!;
        if (!RuleOps.IsKnown(op)) throw new RuleGroupFormatException("filter." + field, "unknown_op", $"“{op}” isn't an operator.");
        JsonElement? value = json.TryGetProperty("value", out var v) ? v.Clone() : null;
        if (RuleOps.TakesList(op) && value is { ValueKind: not JsonValueKind.Array })
            throw new RuleGroupFormatException("filter." + field, "invalid", "in/nin take an array.");
        return new RuleConditionNode(field, op, RuleOps.NeedsValue(op) ? value : null);
    }

    public static JsonElement ToJson(RuleGroupNode node) => JsonValues.From(ToPlain(node));

    public static string ToJsonString(RuleGroupNode node) => ToJson(node).GetRawText();

    private static object? ToPlain(RuleNode node) => node switch
    {
        RuleGroupNode g => new Dictionary<string, object?> { [g.Any ? "any" : "all"] = g.Items.Select(ToPlain).ToList() },
        RuleConditionNode c => RuleOps.NeedsValue(c.Op)
            ? new Dictionary<string, object?> { ["field"] = c.Field, ["op"] = c.Op, ["value"] = c.Value ?? JsonValues.Null }
            : new Dictionary<string, object?> { ["field"] = c.Field, ["op"] = c.Op },
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    public static int Depth(RuleNode node) => node switch
    {
        RuleGroupNode g => 1 + (g.Items.Count == 0 ? 0 : g.Items.Max(i => i is RuleGroupNode ? Depth(i) : 0)),
        _ => 0,
    };

    /// <summary>Every field key the group references.</summary>
    public static IEnumerable<string> FieldsOf(RuleNode node) => node switch
    {
        RuleGroupNode g => g.Items.SelectMany(FieldsOf),
        RuleConditionNode c => [c.Field],
        _ => [],
    };

    /// <summary>Throws when the group is too deep or references a key that isn't in <paramref name="knownKeys"/>.</summary>
    public static void Validate(RuleGroupNode group, IEnumerable<string> knownKeys, string path = "filter")
    {
        if (Depth(group) > MaxDepth) throw new RuleGroupFormatException(path, "too_deep", $"Rules nest at most {MaxDepth} levels.");
        var known = knownKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var key in FieldsOf(group))
            if (!known.Contains(key)) throw new RuleGroupFormatException(path + "." + key, "unknown_field", $"There's no field “{key}”.");
    }

    /// <summary>Combines groups with AND, skipping nulls; null when nothing is left.</summary>
    public static RuleGroupNode? And(params RuleGroupNode?[] groups)
    {
        var present = groups.Where(g => g is not null && g.Items.Count > 0).Cast<RuleNode>().ToList();
        return present.Count switch
        {
            0 => null,
            1 => (RuleGroupNode)present[0],
            _ => new RuleGroupNode(false, present),
        };
    }
}

/// <summary>
/// Evaluates rule groups against row data with the API's semantics: <c>eq</c>/<c>neq</c> compare
/// case-insensitively (numbers numerically, booleans exactly; on multi-value fields "contains
/// this value"), <c>gt…lte</c> compare numbers numerically and anything else as text,
/// <c>contains</c> is a substring (or array membership) match, and missing/null/""/[] are empty.
/// </summary>
public sealed class RuleEvaluator
{
    private readonly Dictionary<string, Field> _fields;

    public RuleEvaluator(IEnumerable<Field>? fields = null)
    {
        _fields = (fields ?? []).GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    /// <summary>True when the group is null/empty or matches the data.</summary>
    public bool Matches(RuleGroupNode? group, IReadOnlyDictionary<string, JsonElement>? data)
    {
        if (group is null || group.Items.Count == 0) return true;
        return MatchesGroup(group, data ?? new Dictionary<string, JsonElement>());
    }

    public bool Matches(RuleGroup? group, IReadOnlyDictionary<string, JsonElement>? data) =>
        Matches(RuleGroups.FromModel(group), data);

    private bool MatchesGroup(RuleGroupNode group, IReadOnlyDictionary<string, JsonElement> data)
    {
        if (group.Items.Count == 0) return true;
        return group.Any ? group.Items.Any(i => MatchesNode(i, data)) : group.Items.All(i => MatchesNode(i, data));
    }

    private bool MatchesNode(RuleNode node, IReadOnlyDictionary<string, JsonElement> data) => node switch
    {
        RuleGroupNode g => MatchesGroup(g, data),
        RuleConditionNode c => MatchesCondition(c, data),
        _ => false,
    };

    public bool MatchesCondition(RuleConditionNode c, IReadOnlyDictionary<string, JsonElement> data)
    {
        var actual = data.TryGetValue(c.Field, out var a) ? a : (JsonElement?)null;
        var empty = JsonValues.IsEmpty(actual);
        switch (c.Op)
        {
            case RuleOps.Empty: return empty;
            case RuleOps.NotEmpty: return !empty;
            case RuleOps.Eq: return !empty ? EqualsValue(actual!.Value, c.Value) : JsonValues.IsEmpty(c.Value);
            case RuleOps.Neq: return !(!empty ? EqualsValue(actual!.Value, c.Value) : JsonValues.IsEmpty(c.Value));
            case RuleOps.In: return !empty && ListOf(c.Value).Any(v => EqualsValue(actual!.Value, v));
            case RuleOps.Nin: return empty || !ListOf(c.Value).Any(v => EqualsValue(actual!.Value, v));
            case RuleOps.Contains: return !empty && Contains(actual!.Value, c.Value);
            case RuleOps.NotContains: return empty || !Contains(actual!.Value, c.Value);
            case RuleOps.Gt: return !empty && Compare(actual!.Value, c.Value) is > 0;
            case RuleOps.Gte: return !empty && Compare(actual!.Value, c.Value) is >= 0;
            case RuleOps.Lt: return !empty && Compare(actual!.Value, c.Value) is < 0;
            case RuleOps.Lte: return !empty && Compare(actual!.Value, c.Value) is <= 0;
            default: return false;
        }
    }

    private static IEnumerable<JsonElement?> ListOf(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Array } arr ? arr.EnumerateArray().Select(e => (JsonElement?)e) : [value];

    /// <summary>eq: arrays match when any element equals; otherwise scalar equality.</summary>
    private static bool EqualsValue(JsonElement actual, JsonElement? expected)
    {
        if (expected is not { } e || e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;
        if (actual.ValueKind == JsonValueKind.Array) return actual.EnumerateArray().Any(x => ScalarEquals(x, e));
        return ScalarEquals(actual, e);
    }

    private static bool ScalarEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind is JsonValueKind.True or JsonValueKind.False || b.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool? ab = AsBool(a), bb = AsBool(b);
            return ab is not null && ab == bb;
        }
        if ((a.ValueKind == JsonValueKind.Number || b.ValueKind == JsonValueKind.Number)
            && JsonValues.TryNumber(a, out var an) && JsonValues.TryNumber(b, out var bn))
            return an.Equals(bn);
        if (a.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object) return JsonElement.DeepEquals(a, b);
        return string.Equals(JsonValues.Text(a), JsonValues.Text(b), StringComparison.OrdinalIgnoreCase);
    }

    private static bool? AsBool(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String when bool.TryParse(e.GetString(), out var b) => b,
        _ => null,
    };

    private static bool Contains(JsonElement actual, JsonElement? needle)
    {
        if (needle is not { } n || JsonValues.IsEmpty(n)) return true;
        if (actual.ValueKind == JsonValueKind.Array)
        {
            if (n.ValueKind == JsonValueKind.Array) return n.EnumerateArray().All(x => actual.EnumerateArray().Any(a => ScalarEquals(a, x)));
            return actual.EnumerateArray().Any(a => ScalarEquals(a, n));
        }
        return JsonValues.Text(actual).Contains(JsonValues.Text(n), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Numbers numerically, anything else as text (ISO dates sort correctly); null when incomparable.</summary>
    private static int? Compare(JsonElement actual, JsonElement? expected)
    {
        if (expected is not { } e || JsonValues.IsEmpty(e)) return null;
        if (actual.ValueKind == JsonValueKind.Array) return null;
        if (JsonValues.TryNumber(actual, out var a) && JsonValues.TryNumber(e, out var b) &&
            (actual.ValueKind == JsonValueKind.Number || e.ValueKind == JsonValueKind.Number))
            return a.CompareTo(b);
        return string.Compare(JsonValues.Text(actual), JsonValues.Text(e), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a field is shown for this row: its visibility rule (if any) matches.</summary>
    public bool IsVisible(Field field, IReadOnlyDictionary<string, JsonElement>? data) =>
        field.Visibility is null || Matches(field.Visibility, data);

    /// <summary>A required field hidden by its visibility rule isn't required.</summary>
    public bool IsRequired(Field field, IReadOnlyDictionary<string, JsonElement>? data) =>
        field.Required && IsVisible(field, data);

    /// <summary>Sort comparison for row values of a field: empty last, numbers numerically, else text.</summary>
    public static int CompareValues(JsonElement? a, JsonElement? b)
    {
        var ae = JsonValues.IsEmpty(a);
        var be = JsonValues.IsEmpty(b);
        if (ae || be) return ae == be ? 0 : ae ? 1 : -1;
        var x = a!.Value;
        var y = b!.Value;
        if (x.ValueKind == JsonValueKind.Number && y.ValueKind == JsonValueKind.Number)
            return x.GetDouble().CompareTo(y.GetDouble());
        if (x.ValueKind is JsonValueKind.True or JsonValueKind.False && y.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return x.GetBoolean().CompareTo(y.GetBoolean());
        var xs = x.ValueKind == JsonValueKind.Array ? string.Join(",", x.EnumerateArray().Select(JsonValues.Text)) : JsonValues.Text(x);
        var ys = y.ValueKind == JsonValueKind.Array ? string.Join(",", y.EnumerateArray().Select(JsonValues.Text)) : JsonValues.Text(y);
        return string.Compare(xs, ys, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase);
    }
}
