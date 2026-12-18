using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Lists;

/// <summary>The field types a list schema can use (<c>Field.type</c>).</summary>
public static class FieldTypes
{
    public const string Text = "text";
    public const string Textarea = "textarea";
    public const string Markdown = "markdown";
    public const string Number = "number";
    public const string Currency = "currency";
    public const string Boolean = "boolean";
    public const string Date = "date";
    public const string DateTime = "datetime";
    public const string Email = "email";
    public const string Url = "url";
    public const string Tel = "tel";
    public const string Select = "select";
    public const string Multiselect = "multiselect";
    public const string Priority = "priority";
    public const string User = "user";
    public const string ListRef = "list_ref";
    public const string Rating = "rating";
    public const string Duration = "duration";
    public const string Location = "location";
    public const string Image = "image";
    public const string File = "file";

    public static readonly IReadOnlyList<string> All =
    [
        Text, Textarea, Markdown, Number, Currency, Boolean, Date, DateTime, Email, Url, Tel,
        Select, Multiselect, Priority, User, ListRef, Rating, Duration, Location, Image, File,
    ];

    /// <summary>A human label for a type, for pickers.</summary>
    public static string Label(string type) => type switch
    {
        Text => "Text",
        Textarea => "Long text",
        Markdown => "Markdown",
        Number => "Number",
        Currency => "Currency",
        Boolean => "Yes / No",
        Date => "Date",
        DateTime => "Date and time",
        Email => "Email",
        Url => "Link",
        Tel => "Phone",
        Select => "Single select",
        Multiselect => "Multi-select",
        Priority => "Priority",
        User => "Person",
        ListRef => "Link to row",
        Rating => "Rating",
        Duration => "Duration",
        Location => "Location",
        Image => "Image",
        File => "File",
        _ => type,
    };

    public static bool HasOptions(string type) => type is Select or Multiselect or Priority;

    public static bool IsNumeric(string type) => type is Number or Currency or Rating or Duration;

    public static bool IsText(string type) => type is Text or Textarea or Markdown or Email or Url or Tel;

    /// <summary>Types that store an array when <c>validation.multiple</c> is set.</summary>
    public static bool SupportsMultiple(string type) => type is User or ListRef or Image or File;

    /// <summary>Whether values of this field are arrays (multiselect, or a multiple-value reference).</summary>
    public static bool IsMultiValue(Field field) =>
        field.Type == Multiselect || (SupportsMultiple(field.Type) && field.Validation?.Multiple == true);

    /// <summary>Max length of a text value when <c>validation.max_length</c> isn't set.</summary>
    public static int DefaultMaxLength(string type) => type switch
    {
        Textarea => 10_000,
        Markdown => 100_000,
        _ => 1_000,
    };

    /// <summary>Priority's default options (low/medium/high/urgent).</summary>
    public static IReadOnlyList<FieldOption> DefaultPriorityOptions { get; } =
    [
        new() { Value = "low", Label = "Low", Color = "#6B7280" },
        new() { Value = "medium", Label = "Medium", Color = "#2563EB" },
        new() { Value = "high", Label = "High", Color = "#D97706" },
        new() { Value = "urgent", Label = "Urgent", Color = "#DC2626" },
    ];

    /// <summary>The options a field offers (priority falls back to the defaults).</summary>
    public static IReadOnlyList<FieldOption> OptionsOf(Field field) =>
        field.Options is { Count: > 0 } o ? o : field.Type == Priority ? DefaultPriorityOptions : Array.Empty<FieldOption>();

    /// <summary>Dynamic defaults allowed for a type.</summary>
    public static IReadOnlyList<string> DynamicDefaultsFor(string type) => type switch
    {
        DateTime => ["now"],
        Date => ["today"],
        User => ["current_user"],
        _ => [],
    };
}

/// <summary>The twelve rule operators (RuleCondition.op).</summary>
public static class RuleOps
{
    public const string Eq = "eq";
    public const string Neq = "neq";
    public const string In = "in";
    public const string Nin = "nin";
    public const string Gt = "gt";
    public const string Gte = "gte";
    public const string Lt = "lt";
    public const string Lte = "lte";
    public const string Contains = "contains";
    public const string NotContains = "not_contains";
    public const string Empty = "empty";
    public const string NotEmpty = "not_empty";

    public static readonly IReadOnlyList<string> All = [Eq, Neq, In, Nin, Gt, Gte, Lt, Lte, Contains, NotContains, Empty, NotEmpty];

    public static bool NeedsValue(string op) => op is not (Empty or NotEmpty);

    public static bool TakesList(string op) => op is In or Nin;

    public static bool IsKnown(string op) => All.Contains(op);

    public static string Label(string op) => op switch
    {
        Eq => "is",
        Neq => "is not",
        In => "is any of",
        Nin => "is none of",
        Gt => "is greater than",
        Gte => "is at least",
        Lt => "is less than",
        Lte => "is at most",
        Contains => "contains",
        NotContains => "doesn't contain",
        Empty => "is empty",
        NotEmpty => "is not empty",
        _ => op,
    };
}

/// <summary>Field key rules: <c>^[a-z][a-z0-9_]{0,62}$</c>, unique per list.</summary>
public static partial class FieldKeys
{
    public const int MaxLength = 63;
    public const int MaxLabelLength = 120;
    public const int MaxFields = 200;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,62}$")]
    private static partial Regex KeyPattern();

    public static bool IsValid(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>Derives a key from a label ("Due date" → <c>due_date</c>), unique among <paramref name="taken"/>.</summary>
    public static string Derive(string? label, IEnumerable<string>? taken = null)
    {
        var sb = new StringBuilder();
        foreach (var ch in (label ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = char.ToLowerInvariant(ch);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var key = sb.ToString().Trim('_');
        if (key.Length == 0) key = "field";
        if (key[0] is >= '0' and <= '9') key = "f_" + key;
        if (key.Length > MaxLength) key = key[..MaxLength].TrimEnd('_');

        var used = new HashSet<string>(taken ?? [], StringComparer.Ordinal);
        if (!used.Contains(key)) return key;
        for (var n = 2; ; n++)
        {
            var suffix = "_" + n.ToString(CultureInfo.InvariantCulture);
            var candidate = (key.Length + suffix.Length > MaxLength ? key[..(MaxLength - suffix.Length)] : key) + suffix;
            if (!used.Contains(candidate)) return candidate;
        }
    }

    /// <summary>Problems with a set of keys: invalid patterns and duplicates. Empty when fine.</summary>
    public static IReadOnlyList<string> Check(IEnumerable<string> keys)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in keys)
        {
            if (!IsValid(k)) errors.Add($"“{k}” isn't a valid key: use lowercase letters, digits and _ , starting with a letter (up to 63).");
            else if (!seen.Add(k)) errors.Add($"The key “{k}” is used twice.");
        }
        return errors;
    }
}

/// <summary>Small helpers for <see cref="JsonElement"/> cell values.</summary>
public static class JsonValues
{
    public static JsonElement Null { get; } = JsonDocument.Parse("null").RootElement.Clone();

    public static JsonElement From(object? value) =>
        value is JsonElement e ? e : JsonSerializer.SerializeToElement(value, IlJson.Options);

    public static JsonElement String(string value) => From(value);

    /// <summary>Missing, null, "" and [] are empty.</summary>
    public static bool IsEmpty(JsonElement? value) => value is not { } v || v.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => v.GetString()!.Length == 0,
        JsonValueKind.Array => v.GetArrayLength() == 0,
        _ => false,
    };

    /// <summary>Structural equality of two values (null and missing are equal).</summary>
    public static bool Same(JsonElement? a, JsonElement? b)
    {
        if (IsEmpty(a) && IsEmpty(b)) return true;
        if (IsEmpty(a) || IsEmpty(b)) return false;
        return JsonElement.DeepEquals(a!.Value, b!.Value);
    }

    /// <summary>Plain text of a scalar (numbers as written, booleans as true/false).</summary>
    public static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.Object when value.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String => l.GetString()!,
        _ => value.GetRawText(),
    };

    public static bool TryNumber(JsonElement value, out double number)
    {
        if (value.ValueKind == JsonValueKind.Number) return value.TryGetDouble(out number);
        if (value.ValueKind == JsonValueKind.String)
            return double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        number = 0;
        return false;
    }

    public static JsonElement? Get(IReadOnlyDictionary<string, JsonElement>? data, string key) =>
        data is not null && data.TryGetValue(key, out var v) ? v : null;
}
