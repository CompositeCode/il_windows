using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Lists;

/// <summary>A parsed cell value (null = empty) or why the text couldn't be used.</summary>
public readonly record struct FieldValueResult(JsonElement? Value, string? Error)
{
    public bool Ok => Error is null;
    public static FieldValueResult Empty => new(null, null);
    public static FieldValueResult Fail(string error) => new(null, error);
    public static FieldValueResult Of(object? value) => new(value is null ? null : JsonValues.From(value), null);
}

/// <summary>
/// Validation, parsing and display of cell values in each type's stored format (the
/// <c>Field.type</c> reference): what the server accepts in <c>data[key]</c>.
/// </summary>
public static partial class FieldValues
{
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,9})?)?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex DateTimePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^\+?[0-9 ().\-]*[0-9][0-9 ().\-]*$")]
    private static partial Regex TelPattern();

    [GeneratedRegex(@"^(?:(?<h>\d+)\s*h)?\s*(?:(?<m>\d+)\s*m(?:in)?)?\s*(?:(?<s>\d+)\s*s)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DurationUnits();

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy/MM/dd", "yyyy-M-d", "yyyy/M/d", "M/d/yyyy", "MM/dd/yyyy", "d MMM yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMMM yyyy",
    ];

    // ── Validation of stored values ──

    /// <summary>Checks a stored value against the field definition; null when valid. Empty values are valid here (see <see cref="ValidateRow"/> for required).</summary>
    public static string? Validate(Field field, JsonElement? value)
    {
        if (JsonValues.IsEmpty(value)) return null;
        var v = value!.Value;
        var val = field.Validation;
        switch (field.Type)
        {
            case FieldTypes.Text:
            case FieldTypes.Textarea:
            case FieldTypes.Markdown:
            {
                if (v.ValueKind != JsonValueKind.String) return "Enter text.";
                var s = v.GetString()!;
                var max = val?.MaxLength ?? FieldTypes.DefaultMaxLength(field.Type);
                if (s.Length > max) return $"Use at most {max:N0} characters.";
                if (val?.MinLength is { } min && s.Length < min) return $"Use at least {min:N0} characters.";
                if (!string.IsNullOrEmpty(val?.Pattern))
                {
                    try
                    {
                        if (!Regex.IsMatch(s, val.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200))) return "This doesn't match the required format.";
                    }
                    catch (ArgumentException) { }
                    catch (RegexMatchTimeoutException) { }
                }
                return null;
            }
            case FieldTypes.Number:
            case FieldTypes.Currency:
            {
                if (v.ValueKind != JsonValueKind.Number) return "Enter a number.";
                var n = v.GetDouble();
                if (val?.Integer == true && Math.Abs(n % 1) > double.Epsilon) return "Enter a whole number.";
                return Range(n, val?.Min, val?.Max);
            }
            case FieldTypes.Rating:
            {
                if (v.ValueKind != JsonValueKind.Number || Math.Abs(v.GetDouble() % 1) > double.Epsilon) return "Choose a rating.";
                return Range(v.GetDouble(), val?.Min ?? 0, val?.Max ?? 5);
            }
            case FieldTypes.Duration:
            {
                if (v.ValueKind != JsonValueKind.Number || Math.Abs(v.GetDouble() % 1) > double.Epsilon || v.GetDouble() < 0)
                    return "Enter a duration (seconds, h:m:s).";
                return Range(v.GetDouble(), val?.Min, val?.Max);
            }
            case FieldTypes.Boolean:
                return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "Choose yes or no.";
            case FieldTypes.Date:
                return v.ValueKind == JsonValueKind.String && DatePattern().IsMatch(v.GetString()!)
                       && DateOnly.TryParseExact(v.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null : "Enter a date (YYYY-MM-DD).";
            case FieldTypes.DateTime:
                return v.ValueKind == JsonValueKind.String && DateTimePattern().IsMatch(v.GetString()!)
                       && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null : "Enter a date and time with a time zone offset.";
            case FieldTypes.Email:
                return v.ValueKind == JsonValueKind.String && EmailPattern().IsMatch(v.GetString()!) ? null : "Enter an email address.";
            case FieldTypes.Url:
                return v.ValueKind == JsonValueKind.String && Uri.TryCreate(v.GetString(), UriKind.Absolute, out var uri)
                       && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                    ? null : "Enter a link starting with http:// or https://.";
            case FieldTypes.Tel:
                return v.ValueKind == JsonValueKind.String && TelPattern().IsMatch(v.GetString()!) ? null : "Enter a phone number (+, digits, spaces, ( ) . -).";
            case FieldTypes.Select:
            case FieldTypes.Priority:
                return v.ValueKind == JsonValueKind.String && FieldTypes.OptionsOf(field).Any(o => o.Value == v.GetString())
                    ? null : "Choose one of the options.";
            case FieldTypes.Multiselect:
            {
                if (v.ValueKind != JsonValueKind.Array) return "Choose from the options.";
                var values = v.EnumerateArray().ToList();
                if (values.Any(x => x.ValueKind != JsonValueKind.String)) return "Choose from the options.";
                var strings = values.Select(x => x.GetString()!).ToList();
                if (strings.Distinct(StringComparer.Ordinal).Count() != strings.Count) return "Choose each option once.";
                var options = FieldTypes.OptionsOf(field).Select(o => o.Value).ToHashSet(StringComparer.Ordinal);
                if (strings.Any(s => !options.Contains(s))) return "Choose from the options.";
                if (val?.MaxSelections is { } maxSel && strings.Count > maxSel) return $"Choose at most {maxSel}.";
                return null;
            }
            case FieldTypes.User:
                return CheckIds(field, v, "u_", "Choose a person.");
            case FieldTypes.ListRef:
                return CheckIds(field, v, "r_", "Choose a row.");
            case FieldTypes.Image:
            case FieldTypes.File:
                return CheckIds(field, v, "md_", field.Type == FieldTypes.Image ? "Upload an image." : "Upload a file.");
            case FieldTypes.Location:
            {
                if (v.ValueKind != JsonValueKind.Object) return "Enter a latitude and longitude.";
                double? lat = null, lng = null;
                foreach (var p in v.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case "lat" when p.Value.ValueKind == JsonValueKind.Number: lat = p.Value.GetDouble(); break;
                        case "lng" when p.Value.ValueKind == JsonValueKind.Number: lng = p.Value.GetDouble(); break;
                        case "label" when p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length > 200) return "Use a label of at most 200 characters.";
                            break;
                        default: return "A location has lat, lng and an optional label.";
                    }
                }
                if (lat is not { } la || la is < -90 or > 90) return "Latitude must be between -90 and 90.";
                if (lng is not { } lo || lo is < -180 or > 180) return "Longitude must be between -180 and 180.";
                return null;
            }
            default:
                return null;
        }
    }

    private static string? Range(double n, double? min, double? max)
    {
        if (min is { } lo && n < lo) return $"Use {Num(lo)} or more.";
        if (max is { } hi && n > hi) return $"Use {Num(hi)} or less.";
        return null;
    }

    private static string Num(double d) => d.ToString("0.##", CultureInfo.CurrentCulture);

    private static string? CheckIds(Field field, JsonElement v, string prefix, string message)
    {
        if (field.Validation?.Multiple == true)
        {
            if (v.ValueKind != JsonValueKind.Array) return message;
            var items = v.EnumerateArray().ToList();
            if (items.Any(x => x.ValueKind != JsonValueKind.String || !x.GetString()!.StartsWith(prefix, StringComparison.Ordinal))) return message;
            if (field.Validation.MaxSelections is { } max && items.Count > max) return $"Choose at most {max}.";
            return null;
        }
        return v.ValueKind == JsonValueKind.String && v.GetString()!.StartsWith(prefix, StringComparison.Ordinal) ? null : message;
    }

    /// <summary>
    /// Checks a whole row: undeclared keys, value formats and required fields (a required field
    /// hidden by its visibility rule isn't required). With <paramref name="partial"/>, only the
    /// keys present are checked (a PATCH). Returns errors by field key.
    /// </summary>
    public static Dictionary<string, string> ValidateRow(IReadOnlyList<Field> fields, IReadOnlyDictionary<string, JsonElement> data, bool partial = false)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var byKey = fields.Where(f => f.ArchivedAt is null).ToDictionary(f => f.Key, StringComparer.Ordinal);
        foreach (var key in data.Keys)
            if (!byKey.ContainsKey(key)) errors[key] = "undeclared_key";
        var evaluator = new RuleEvaluator(fields);
        foreach (var field in byKey.Values)
        {
            var present = data.TryGetValue(field.Key, out var v);
            if (partial && !present) continue;
            var error = Validate(field, present ? v : null);
            if (error is not null) { errors[field.Key] = error; continue; }
            if (JsonValues.IsEmpty(present ? v : null) && evaluator.IsRequired(field, data))
                errors[field.Key] = "This field is required.";
        }
        return errors;
    }

    // ── Parsing text input ──

    /// <summary>
    /// Turns typed or pasted text into the stored value for the field. Empty text is an empty
    /// value. Select values match an option's value or label, case-insensitively.
    /// </summary>
    public static FieldValueResult Parse(Field field, string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0) return FieldValueResult.Empty;
        FieldValueResult result;
        switch (field.Type)
        {
            case FieldTypes.Text:
            case FieldTypes.Textarea:
            case FieldTypes.Markdown:
                result = FieldValueResult.Of(field.Type == FieldTypes.Text ? t : text!.Trim('\r', '\n'));
                break;
            case FieldTypes.Number:
            case FieldTypes.Currency:
                result = ParseNumber(t, field.Type == FieldTypes.Currency) is { } n ? FieldValueResult.Of(Normalize(n)) : FieldValueResult.Fail("Enter a number.");
                break;
            case FieldTypes.Rating:
                if (t.All(c => c is '★' or '☆')) result = FieldValueResult.Of(t.Count(c => c == '★'));
                else if (t.EndsWith("/5", StringComparison.Ordinal) && int.TryParse(t[..^2], out var r5)) result = FieldValueResult.Of(r5);
                else result = int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? FieldValueResult.Of(r) : FieldValueResult.Fail("Choose a rating.");
                break;
            case FieldTypes.Duration:
                result = ParseDuration(t) is { } secs ? FieldValueResult.Of(secs) : FieldValueResult.Fail("Enter a duration (seconds, h:m:s or 1h 30m).");
                break;
            case FieldTypes.Boolean:
                result = ParseBool(t) is { } b ? FieldValueResult.Of(b) : FieldValueResult.Fail("Choose yes or no.");
                break;
            case FieldTypes.Date:
                result = ParseDate(t) is { } d ? FieldValueResult.Of(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : FieldValueResult.Fail("Enter a date (YYYY-MM-DD).");
                break;
            case FieldTypes.DateTime:
                result = ParseDateTime(t) is { } dt ? FieldValueResult.Of(FormatDateTime(dt)) : FieldValueResult.Fail("Enter a date and time.");
                break;
            case FieldTypes.Url:
                result = FieldValueResult.Of(t.Contains("://", StringComparison.Ordinal) ? t : "https://" + t);
                break;
            case FieldTypes.Email:
            case FieldTypes.Tel:
                result = FieldValueResult.Of(t);
                break;
            case FieldTypes.Select:
            case FieldTypes.Priority:
                result = MatchOption(field, t) is { } option ? FieldValueResult.Of(option) : FieldValueResult.Fail($"“{t}” isn't one of the options.");
                break;
            case FieldTypes.Multiselect:
            {
                var parts = SplitList(t);
                var values = new List<string>();
                foreach (var p in parts)
                {
                    if (MatchOption(field, p) is not { } opt) return FieldValueResult.Fail($"“{p}” isn't one of the options.");
                    if (!values.Contains(opt)) values.Add(opt);
                }
                result = FieldValueResult.Of(values);
                break;
            }
            case FieldTypes.User:
            case FieldTypes.ListRef:
            case FieldTypes.Image:
            case FieldTypes.File:
            {
                var ids = SplitList(t);
                result = field.Validation?.Multiple == true ? FieldValueResult.Of(ids) : ids.Count == 1 ? FieldValueResult.Of(ids[0]) : FieldValueResult.Fail("Choose one.");
                break;
            }
            case FieldTypes.Location:
                result = ParseLocation(t);
                break;
            default:
                result = FieldValueResult.Of(t);
                break;
        }
        if (!result.Ok) return result;
        var error = Validate(field, result.Value);
        return error is null ? result : FieldValueResult.Fail(error);
    }

    private static object Normalize(double n) =>
        Math.Abs(n % 1) < double.Epsilon && Math.Abs(n) < 9e15 ? (long)n : n;

    private static double? ParseNumber(string t, bool currency)
    {
        var s = t;
        if (currency || s.IndexOfAny(['$', '€', '£', '¥']) >= 0)
        {
            var sb = new StringBuilder();
            foreach (var c in s) if (char.IsDigit(c) || c is '.' or ',' or '-' or '+' or 'e' or 'E') sb.Append(c);
            s = sb.ToString();
        }
        if (s.StartsWith('(') && s.EndsWith(')')) s = "-" + s[1..^1];
        if (double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var n)) return n;
        if (double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out n)) return n;
        return null;
    }

    public static bool? ParseBool(string t) => t.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "y" or "1" or "x" or "✓" or "✔" or "on" or "checked" => true,
        "false" or "no" or "n" or "0" or "off" or "unchecked" => false,
        _ => null,
    };

    public static DateOnly? ParseDate(string t)
    {
        if (DateOnly.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)) return DateOnly.FromDateTime(dto.DateTime);
        if (DateOnly.TryParse(t, CultureInfo.CurrentCulture, DateTimeStyles.None, out d)) return d;
        return null;
    }

    public static DateTimeOffset? ParseDateTime(string t)
    {
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto)) return dto;
        if (DateTimeOffset.TryParse(t, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out dto)) return dto;
        return null;
    }

    /// <summary>ISO 8601 with offset, the stored datetime format.</summary>
    public static string FormatDateTime(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
        (value.Offset == TimeSpan.Zero ? "Z" : value.ToString("zzz", CultureInfo.InvariantCulture));

    /// <summary>Seconds from "90", "1:30", "1:02:03", "1h 30m", "45m" or "20s".</summary>
    public static long? ParseDuration(string t)
    {
        t = t.Trim();
        if (long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var secs)) return secs;
        if (t.Contains(':'))
        {
            var parts = t.Split(':');
            if (parts.Length is < 2 or > 3 || parts.Any(p => !long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return null;
            var n = parts.Select(p => long.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            return n.Length == 3 ? n[0] * 3600 + n[1] * 60 + n[2] : n[0] * 60 + n[1];
        }
        var m = DurationUnits().Match(t);
        if (!m.Success || (!m.Groups["h"].Success && !m.Groups["m"].Success && !m.Groups["s"].Success)) return null;
        long G(string g) => m.Groups[g].Success ? long.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        return G("h") * 3600 + G("m") * 60 + G("s");
    }

    private static FieldValueResult ParseLocation(string t)
    {
        var parts = t.Split(',', 3, StringSplitOptions.TrimEntries);
        if (parts.Length < 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng))
            return FieldValueResult.Fail("Enter “latitude, longitude” and an optional label.");
        var value = new Dictionary<string, object> { ["lat"] = lat, ["lng"] = lng };
        if (parts.Length == 3 && parts[2].Length > 0) value["label"] = parts[2];
        return FieldValueResult.Of(value);
    }

    private static string? MatchOption(Field field, string text)
    {
        var options = FieldTypes.OptionsOf(field);
        return options.FirstOrDefault(o => o.Value == text)?.Value
               ?? options.FirstOrDefault(o => string.Equals(o.Value, text, StringComparison.OrdinalIgnoreCase))?.Value
               ?? options.FirstOrDefault(o => string.Equals(o.Label, text, StringComparison.OrdinalIgnoreCase))?.Value;
    }

    private static List<string> SplitList(string t) =>
        t.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    // ── Display ──

    /// <summary>The text to show (or to start editing from) for a stored value.</summary>
    public static string Format(Field field, JsonElement? value)
    {
        if (JsonValues.IsEmpty(value)) return "";
        var v = value!.Value;
        switch (field.Type)
        {
            case FieldTypes.Boolean:
                return v.ValueKind == JsonValueKind.True ? "Yes" : v.ValueKind == JsonValueKind.False ? "No" : JsonValues.Text(v);
            case FieldTypes.Select:
            case FieldTypes.Priority:
                return OptionLabel(field, JsonValues.Text(v));
            case FieldTypes.Multiselect:
                return v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(x => OptionLabel(field, JsonValues.Text(x)))) : JsonValues.Text(v);
            case FieldTypes.Duration:
                return JsonValues.TryNumber(v, out var secs) ? FormatDuration((long)secs) : JsonValues.Text(v);
            case FieldTypes.Currency:
                return JsonValues.TryNumber(v, out var amount)
                    ? (field.Validation?.Currency is { Length: > 0 } code ? code + " " : "") + amount.ToString("N2", CultureInfo.CurrentCulture)
                    : JsonValues.Text(v);
            case FieldTypes.Location:
                if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("lat", out var lat) && v.TryGetProperty("lng", out var lng))
                {
                    var coords = $"{lat.GetRawText()}, {lng.GetRawText()}";
                    return v.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? $"{l.GetString()}, {coords}" : coords;
                }
                return JsonValues.Text(v);
            default:
                return v.ValueKind == JsonValueKind.Array ? string.Join(", ", v.EnumerateArray().Select(JsonValues.Text)) : JsonValues.Text(v);
        }
    }

    /// <summary>Text for editing (round-trips through <see cref="Parse"/>).</summary>
    public static string EditText(Field field, JsonElement? value)
    {
        if (JsonValues.IsEmpty(value)) return "";
        var v = value!.Value;
        return field.Type switch
        {
            FieldTypes.Currency => JsonValues.Text(v),
            FieldTypes.Location when v.ValueKind == JsonValueKind.Object =>
                $"{v.GetProperty("lat").GetRawText()}, {v.GetProperty("lng").GetRawText()}" +
                (v.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? ", " + l.GetString() : ""),
            _ => Format(field, value),
        };
    }

    public static string FormatDuration(long seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(long)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string OptionLabel(Field field, string value) =>
        FieldTypes.OptionsOf(field).FirstOrDefault(o => o.Value == value)?.Label ?? value;

    /// <summary>A Bing Maps URI for a location value (<c>bingmaps:?cp=lat~lng</c>).</summary>
    public static Uri? MapsUri(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } v || !v.TryGetProperty("lat", out var lat) || !v.TryGetProperty("lng", out var lng)) return null;
        return new Uri($"bingmaps:?cp={lat.GetRawText()}~{lng.GetRawText()}&lvl=14");
    }

    /// <summary>The default value for a new row, resolving dynamic defaults.</summary>
    public static JsonElement? DefaultFor(Field field, string? currentUserId, DateTimeOffset now)
    {
        switch (field.DefaultDynamic)
        {
            case "now": return JsonValues.From(FormatDateTime(now));
            case "today": return JsonValues.From(now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case "current_user" when currentUserId is not null:
                return field.Validation?.Multiple == true ? JsonValues.From(new[] { currentUserId }) : JsonValues.From(currentUserId);
        }
        return JsonValues.IsEmpty(field.DefaultValue) ? null : field.DefaultValue;
    }
}
