using System.Text.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.E2E.Lists;

/// <summary>Pure logic in InterlinedList.Core.Lists: rules, values, keys, clipboard parsing, positions.</summary>
public sealed class ListsCoreTests
{
    private static readonly List<Field> Fields =
    [
        ListsKit.Text("name", "Name", required: true),
        ListsKit.Select("status", "Status", "todo", "doing", "done"),
        new() { Key = "tags", Label = "Tags", Type = FieldTypes.Multiselect, Options = [new() { Value = "red", Label = "Red" }, new() { Value = "blue", Label = "Blue" }] },
        ListsKit.Of("points", "Points", FieldTypes.Number),
        ListsKit.Of("done", "Done", FieldTypes.Boolean),
        ListsKit.Of("due", "Due", FieldTypes.Date),
    ];

    private static Dictionary<string, JsonElement> Data(object o) => ListsKit.Row(o);

    private static bool Match(string json, object data) =>
        new RuleEvaluator(Fields).Matches(RuleGroups.Parse(json), Data(data));

    [Fact]
    public void Rule_operators_follow_the_api_semantics()
    {
        var row = new { name = "Write SPEC", status = "doing", tags = new[] { "red", "blue" }, points = 5, done = false, due = "2027-01-15" };
        Assert.True(Match("""{"all":[{"field":"name","op":"eq","value":"write spec"}]}""", row)); // case-insensitive
        Assert.True(Match("""{"all":[{"field":"points","op":"eq","value":5.0}]}""", row));         // numerically
        Assert.True(Match("""{"all":[{"field":"points","op":"eq","value":"5"}]}""", row));
        Assert.False(Match("""{"all":[{"field":"done","op":"eq","value":"no"}]}""", row));        // booleans exactly
        Assert.True(Match("""{"all":[{"field":"done","op":"eq","value":false}]}""", row));
        Assert.True(Match("""{"all":[{"field":"tags","op":"eq","value":"BLUE"}]}""", row));       // contains this value
        Assert.True(Match("""{"all":[{"field":"status","op":"in","value":["todo","doing"]}]}""", row));
        Assert.True(Match("""{"all":[{"field":"status","op":"nin","value":["done"]}]}""", row));
        Assert.True(Match("""{"all":[{"field":"points","op":"gt","value":4},{"field":"points","op":"lte","value":5}]}""", row));
        Assert.True(Match("""{"all":[{"field":"due","op":"gte","value":"2027-01-01"},{"field":"due","op":"lt","value":"2027-02-01"}]}""", row));
        Assert.True(Match("""{"all":[{"field":"name","op":"contains","value":"spec"}]}""", row));
        Assert.True(Match("""{"all":[{"field":"tags","op":"not_contains","value":"green"}]}""", row));
        Assert.True(Match("""{"all":[{"field":"missing","op":"empty"},{"field":"name","op":"not_empty"}]}""", row));
        Assert.True(Match("""{"any":[{"field":"status","op":"eq","value":"done"},{"all":[{"field":"points","op":"gte","value":5},{"field":"done","op":"neq","value":true}]}]}""", row));
        Assert.False(Match("""{"all":[{"field":"status","op":"eq","value":"done"}]}""", row));
        // Empty values: missing, null, "" and [] are empty; comparisons on empty fail.
        Assert.True(Match("""{"all":[{"field":"tags","op":"empty"}]}""", new { tags = Array.Empty<string>() }));
        Assert.True(Match("""{"all":[{"field":"name","op":"empty"}]}""", new { name = "" }));
        Assert.False(Match("""{"all":[{"field":"points","op":"lt","value":10}]}""", new { name = "x" }));
    }

    [Fact]
    public void Rule_groups_round_trip_and_reject_bad_shapes()
    {
        var group = RuleGroupNode.AnyOf(
            RuleConditionNode.Of("status", RuleOps.Eq, "done"),
            RuleGroupNode.AllOf(RuleConditionNode.Of("points", RuleOps.Gt, 3), RuleConditionNode.Of("name", RuleOps.NotEmpty)));
        var json = RuleGroups.ToJsonString(group);
        Assert.Equal("""{"any":[{"field":"status","op":"eq","value":"done"},{"all":[{"field":"points","op":"gt","value":3},{"field":"name","op":"not_empty"}]}]}""", json);
        var parsed = RuleGroups.Parse(json);
        Assert.Equal(json, RuleGroups.ToJsonString(parsed));
        Assert.Equal(2, RuleGroups.Depth(parsed));
        var model = RuleGroups.ToModel(parsed);
        Assert.Equal(json, RuleGroups.ToJsonString(RuleGroups.FromModel(model)!));

        // Nine levels is too deep; unknown fields and bare conditions are rejected.
        var deep = "{\"field\":\"name\",\"op\":\"empty\"}";
        for (var i = 0; i < 9; i++) deep = "{\"all\":[" + deep + "]}";
        Assert.Equal("too_deep", Assert.Throws<RuleGroupFormatException>(() => RuleGroups.Parse(deep)).Code);
        Assert.Equal("unknown_field", Assert.Throws<RuleGroupFormatException>(() => RuleGroups.Validate(parsed, ["status", "name"])).Code);
        Assert.Throws<RuleGroupFormatException>(() => RuleGroups.Parse("""{"field":"name","op":"eq","value":"x"}"""));
        Assert.Throws<RuleGroupFormatException>(() => RuleGroups.Parse("""{"all":[{"field":"name","op":"like"}]}"""));
        Assert.Throws<RuleGroupFormatException>(() => RuleGroups.Parse("not json"));
    }

    [Fact]
    public void A_required_field_hidden_by_its_rule_is_not_required()
    {
        var fields = new List<Field>
        {
            ListsKit.Select("kind", "Kind", "bug", "idea"),
            new() { Key = "steps", Label = "Steps", Type = FieldTypes.Textarea, Required = true,
                    Visibility = RuleGroups.ToModel(RuleGroupNode.AllOf(RuleConditionNode.Of("kind", RuleOps.Eq, "bug"))) },
        };
        Assert.Empty(FieldValues.ValidateRow(fields, Data(new { kind = "idea" })));
        Assert.Equal("This field is required.", FieldValues.ValidateRow(fields, Data(new { kind = "bug" }))["steps"]);
        Assert.Empty(FieldValues.ValidateRow(fields, Data(new { kind = "bug", steps = "1. Open" })));
        Assert.Equal("undeclared_key", FieldValues.ValidateRow(fields, Data(new { kind = "bug", steps = "x", other = 1 }))["other"]);
        var evaluator = new RuleEvaluator(fields);
        Assert.False(evaluator.IsVisible(fields[1], Data(new { kind = "idea" })));
        Assert.True(evaluator.IsRequired(fields[1], Data(new { kind = "bug" })));
    }

    public static TheoryData<string, string, bool> StoredValues => new()
    {
        { FieldTypes.Text, "\"hello\"", true },
        { FieldTypes.Text, "5", false },
        { FieldTypes.Number, "12.5", true },
        { FieldTypes.Number, "\"12\"", false },
        { FieldTypes.Boolean, "true", true },
        { FieldTypes.Boolean, "\"yes\"", false },
        { FieldTypes.Date, "\"2027-02-28\"", true },
        { FieldTypes.Date, "\"2027-02-30\"", false },
        { FieldTypes.Date, "\"28/02/2027\"", false },
        { FieldTypes.DateTime, "\"2027-02-28T10:30:00+01:00\"", true },
        { FieldTypes.DateTime, "\"2027-02-28T10:30:00Z\"", true },
        { FieldTypes.DateTime, "\"2027-02-28T10:30:00\"", false },
        { FieldTypes.Email, "\"ada@example.com\"", true },
        { FieldTypes.Email, "\"ada@\"", false },
        { FieldTypes.Url, "\"https://interlinedlist.com/x\"", true },
        { FieldTypes.Url, "\"ftp://example.com\"", false },
        { FieldTypes.Tel, "\"+1 (555) 010-2030\"", true },
        { FieldTypes.Tel, "\"call me\"", false },
        { FieldTypes.Rating, "4", true },
        { FieldTypes.Rating, "6", false },
        { FieldTypes.Duration, "3600", true },
        { FieldTypes.Duration, "-5", false },
        { FieldTypes.Priority, "\"urgent\"", true },
        { FieldTypes.Priority, "\"whenever\"", false },
        { FieldTypes.User, "\"u_01ABC\"", true },
        { FieldTypes.User, "\"usr_01ABC\"", false },
        { FieldTypes.ListRef, "\"r_01ABC\"", true },
        { FieldTypes.Image, "\"md_01ABC\"", true },
        { FieldTypes.File, "\"r_01ABC\"", false },
        { FieldTypes.Location, """{"lat":51.5,"lng":-0.12,"label":"London"}""", true },
        { FieldTypes.Location, """{"lat":91,"lng":0}""", false },
        { FieldTypes.Location, """{"lat":1,"lng":2,"zoom":3}""", false },
    };

    [Theory]
    [MemberData(nameof(StoredValues))]
    public void Stored_values_are_validated_per_type(string type, string json, bool valid)
    {
        var field = new Field { Key = "f", Label = "F", Type = type };
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(valid, FieldValues.Validate(field, doc.RootElement) is null);
    }

    [Fact]
    public void Validation_options_apply()
    {
        var text = new Field { Key = "t", Label = "T", Type = FieldTypes.Text, Validation = new FieldValidation { MinLength = 2, MaxLength = 4, Pattern = "^[a-z]+$" } };
        Assert.NotNull(FieldValues.Validate(text, JsonValues.From("a")));
        Assert.NotNull(FieldValues.Validate(text, JsonValues.From("abcde")));
        Assert.NotNull(FieldValues.Validate(text, JsonValues.From("AB")));
        Assert.Null(FieldValues.Validate(text, JsonValues.From("abc")));
        Assert.NotNull(FieldValues.Validate(new Field { Key = "t", Label = "T", Type = FieldTypes.Text }, JsonValues.From(new string('x', 1001))));
        Assert.Null(FieldValues.Validate(new Field { Key = "t", Label = "T", Type = FieldTypes.Textarea }, JsonValues.From(new string('x', 1001))));

        var integer = new Field { Key = "n", Label = "N", Type = FieldTypes.Number, Validation = new FieldValidation { Integer = true, Min = 1, Max = 10 } };
        Assert.NotNull(FieldValues.Validate(integer, JsonValues.From(2.5)));
        Assert.NotNull(FieldValues.Validate(integer, JsonValues.From(11)));
        Assert.Null(FieldValues.Validate(integer, JsonValues.From(10)));

        var stars = new Field { Key = "r", Label = "R", Type = FieldTypes.Rating, Validation = new FieldValidation { Min = 1, Max = 10 } };
        Assert.Null(FieldValues.Validate(stars, JsonValues.From(8)));
        Assert.NotNull(FieldValues.Validate(stars, JsonValues.From(0)));

        var people = new Field { Key = "p", Label = "P", Type = FieldTypes.User, Validation = new FieldValidation { Multiple = true, MaxSelections = 2 } };
        Assert.Null(FieldValues.Validate(people, JsonValues.From(new[] { "u_1", "u_2" })));
        Assert.NotNull(FieldValues.Validate(people, JsonValues.From(new[] { "u_1", "u_2", "u_3" })));
        Assert.NotNull(FieldValues.Validate(people, JsonValues.From("u_1")));

        var tags = Fields[2];
        Assert.Null(FieldValues.Validate(tags, JsonValues.From(new[] { "red" })));
        Assert.NotNull(FieldValues.Validate(tags, JsonValues.From(new[] { "red", "red" })));
        Assert.NotNull(FieldValues.Validate(tags, JsonValues.From(new[] { "green" })));
    }

    [Fact]
    public void Typed_and_pasted_text_becomes_the_stored_value()
    {
        string P(string type, string text, FieldValidation? v = null, List<FieldOption>? options = null) =>
            FieldValues.Parse(new Field { Key = "f", Label = "F", Type = type, Validation = v, Options = options }, text) is { Ok: true } r
                ? r.Value?.GetRawText() ?? "null" : "error";

        Assert.Equal("1234.5", P(FieldTypes.Currency, "$1,234.50", new FieldValidation { Currency = "USD" }));
        Assert.Equal("42", P(FieldTypes.Number, "42"));
        Assert.Equal("error", P(FieldTypes.Number, "forty"));
        Assert.Equal("true", P(FieldTypes.Boolean, "Yes"));
        Assert.Equal("false", P(FieldTypes.Boolean, "n"));
        Assert.Equal("null", P(FieldTypes.Boolean, ""));
        Assert.Equal("\"2027-03-04\"", P(FieldTypes.Date, "2027/03/04"));
        Assert.Equal("\"2027-03-04\"", P(FieldTypes.Date, "March 4, 2027"));
        Assert.Equal("\"2027-03-04T10:15:00\\u002B02:00\"", P(FieldTypes.DateTime, "2027-03-04T10:15:00+02:00"));
        Assert.Equal("5400", P(FieldTypes.Duration, "1:30:00"));
        Assert.Equal("5400", P(FieldTypes.Duration, "1h 30m"));
        Assert.Equal("90", P(FieldTypes.Duration, "1:30"));
        Assert.Equal("3", P(FieldTypes.Rating, "★★★☆☆"));
        Assert.Equal("""{"lat":51.5,"lng":-0.12,"label":"London"}""", P(FieldTypes.Location, "51.5, -0.12, London"));
        Assert.Equal("\"https://example.com\"", P(FieldTypes.Url, "example.com"));
        Assert.Equal("\"doing\"", P(FieldTypes.Select, "Doing", options: Fields[1].Options));
        Assert.Equal("error", P(FieldTypes.Select, "Blocked", options: Fields[1].Options));
        Assert.Equal("[\"red\",\"blue\"]", P(FieldTypes.Multiselect, "Red, blue", options: Fields[2].Options));
        Assert.Equal("[\"u_1\",\"u_2\"]", P(FieldTypes.User, "u_1, u_2", new FieldValidation { Multiple = true }));
        Assert.Equal("\"high\"", P(FieldTypes.Priority, "High"));

        var duration = new Field { Key = "d", Label = "D", Type = FieldTypes.Duration };
        Assert.Equal("1:30:00", FieldValues.Format(duration, JsonValues.From(5400)));
        Assert.Equal("Yes", FieldValues.Format(Fields[4], JsonValues.From(true)));
        Assert.Equal("Red, Blue", FieldValues.Format(Fields[2], JsonValues.From(new[] { "red", "blue" })));
    }

    [Fact]
    public void Field_keys_are_checked_and_derived()
    {
        Assert.True(FieldKeys.IsValid("due_date"));
        Assert.True(FieldKeys.IsValid("a" + new string('b', 62)));
        Assert.False(FieldKeys.IsValid("a" + new string('b', 63)));
        Assert.False(FieldKeys.IsValid("Due"));
        Assert.False(FieldKeys.IsValid("1st"));
        Assert.False(FieldKeys.IsValid("due-date"));
        Assert.Equal("due_date", FieldKeys.Derive("Due date"));
        Assert.Equal("cafe_menu", FieldKeys.Derive("Café menu!"));
        Assert.Equal("f_2nd_place", FieldKeys.Derive("2nd place"));
        Assert.Equal("name_2", FieldKeys.Derive("Name", ["name"]));
        Assert.Equal("field", FieldKeys.Derive("!!!"));
        Assert.Equal(2, FieldKeys.Check(["ok", "Bad", "ok"]).Count);
    }

    [Fact]
    public void Spreadsheet_clipboard_text_is_parsed()
    {
        var rows = DelimitedText.ParseTsv("Name\tNotes\r\nAda\t\"line one\nline two\"\r\nGrace\t\"say \"\"hi\"\"\"\r\n\t\r\n");
        Assert.Equal(4, rows.Count);
        Assert.Equal(["Name", "Notes"], rows[0]);
        Assert.Equal("line one\nline two", rows[1][1]);
        Assert.Equal("say \"hi\"", rows[2][1]);
        Assert.Equal(["", ""], rows[3]);
        Assert.Equal(',', DelimitedText.Detect("a,b,c\n1,2,3"));
        Assert.Equal([["a", "b, c"], ["1", "2"]], DelimitedText.ParseCsv("a,\"b, c\"\n1,2\n"));
        var tsv = DelimitedText.ToTsv([["x", "tab\there"]]);
        Assert.Equal([["x", "tab\there"]], DelimitedText.ParseTsv(tsv));
    }

    [Fact]
    public void Fractional_positions_sort_between_their_neighbours()
    {
        var keys = new List<string> { FractionalIndex.After(null) };
        for (var i = 0; i < 50; i++) keys.Add(FractionalIndex.After(keys[^1]));
        for (var i = 0; i < 50; i++) keys.Insert(0, FractionalIndex.Before(keys[0]));
        var middle = FractionalIndex.Between(keys[10], keys[11]);
        Assert.True(string.CompareOrdinal(keys[10], middle) < 0 && string.CompareOrdinal(middle, keys[11]) < 0);
        Assert.Equal(keys, keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
        var a = "V";
        var b = FractionalIndex.After(a);
        for (var i = 0; i < 30; i++) b = FractionalIndex.Between(a, b); // repeated halving keeps working
        Assert.True(string.CompareOrdinal(a, b) < 0);
        Assert.Throws<ArgumentException>(() => FractionalIndex.Between("b", "a"));
    }
}
