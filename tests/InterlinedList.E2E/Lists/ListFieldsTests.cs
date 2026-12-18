using InterlinedList.Core.Lists;
using InterlinedList.E2E.Support;

namespace InterlinedList.E2E.Lists;

public sealed class ListFieldsTests
{
    [Fact]
    public async Task Fields_window_adds_edits_reorders_archives_and_restores_with_if_match()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync();
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var editor = await detail.OpenFieldsEditorAsync();
        Assert.Equal(6, editor.Fields.Count);
        Assert.Contains("\"schema_version\": 1", editor.SchemaJson);

        // Add: key derived from the label, validated client-side (unique, pattern).
        var field = editor.NewField();
        field.Label = "Owner email";
        Assert.Equal("owner_email", field.Key);
        field.Key = "Email";
        Assert.False(await editor.SaveAsync());
        Assert.Contains("must start with a letter", editor.ErrorMessage);
        field.Key = "email";
        Assert.False(await editor.SaveAsync());
        Assert.Contains("already uses the key", editor.ErrorMessage);
        field.Key = "owner_email";
        field.Type = FieldTypes.Email;
        field.HelpText = "Who to ask";
        Assert.True(await editor.SaveAsync());
        Assert.Equal(2, editor.SchemaVersion);
        var add = app.Requests("POST", $"/v1/lists/{list.Id}/fields").Single();
        Assert.Equal("W/\"1\"", add.Headers["If-Match"]);
        await TestApp.Eventually(() => detail.Fields.Any(f => f.Key == "owner_email")); // the list re-reads its schema

        // Edit sends only what changed.
        var points = editor.Fields.First(f => f.Key == "points");
        editor.Selected = points;
        points.Label = "Story points";
        points.Integer = true;
        points.Min = 0;
        Assert.True(await editor.SaveAsync());
        var patch = app.Requests("PATCH", $"/v1/lists/{list.Id}/fields/points").Single();
        Assert.Equal("W/\"2\"", patch.Headers["If-Match"]);
        Assert.Contains("\"label\":\"Story points\"", patch.Body);
        Assert.DoesNotContain("\"type\"", patch.Body);

        // Reorder.
        Assert.True(await editor.MoveUpAsync(editor.Fields.First(f => f.Key == "status")));
        Assert.Equal(["status", "name"], editor.Fields.Take(2).Select(f => f.Key));

        // Archive and restore.
        app.Dialogs.Answer(true);
        Assert.True(await editor.ArchiveAsync(editor.Fields.First(f => f.Key == "done")));
        Assert.DoesNotContain(editor.Fields, f => f.Key == "done");
        var archived = Assert.Single(editor.ArchivedFields);
        Assert.Equal("done", archived.Key);
        Assert.True(await editor.RestoreAsync(archived));
        Assert.Contains(editor.Fields, f => f.Key == "done");
        Assert.Empty(editor.ArchivedFields);

        // Someone else changes the schema: the next write is refused and the fields reload.
        await app.Lists().ArchiveFieldAsync(list.Id, "due", editor.SchemaVersion);
        editor.Selected = editor.Fields.First(f => f.Key == "name");
        editor.Selected.Label = "Title";
        Assert.False(await editor.SaveAsync());
        Assert.Contains("Someone else changed the fields", editor.ErrorMessage);
        Assert.DoesNotContain(editor.Fields, f => f.Key == "due");

        editor.CopySchemaJsonCommand.Execute(null);
        Assert.Contains("\"fields\"", app.Clipboard.Text);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Changing_a_type_checks_rows_first_and_never_rewrites_data()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "a", email = "a@example.com" }, new { name = "b", email = "b@example.com" }, new { name = "c" }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var editor = await detail.OpenFieldsEditorAsync();
        var email = editor.Fields.First(f => f.Key == "email");
        editor.Selected = email;
        email.Type = FieldTypes.Url;

        var check = await editor.CheckRowsAsync();
        Assert.True(check!.DryRun);
        Assert.Equal(2, check.FailingCount);
        Assert.Contains("2 rows have values that won't fit", editor.TypeCheckSummary);
        Assert.Equal(1, editor.SchemaVersion); // nothing saved

        app.Dialogs.Answer(false); // "Change type?" → Cancel
        Assert.False(await editor.SaveAsync());
        Assert.Equal(FieldTypes.Email, (await app.Lists().GetFieldsAsync(list.Id)).Data.First(f => f.Key == "email").Type);

        app.Dialogs.Answer(true);
        Assert.True(await editor.SaveAsync());
        Assert.Equal(FieldTypes.Url, (await app.Lists().GetFieldsAsync(list.Id)).Data.First(f => f.Key == "email").Type);
        Assert.Contains(app.Dialogs.Shown, s => s.Contains("2 rows have values that won't fit"));
        var rows = await app.Lists().GetRowsAsync(list.Id, new Api.Clients.RowsQuery());
        Assert.Equal("a@example.com", rows.Data[0].Data["email"].GetString()); // data kept as is
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Visibility_rules_hide_fields_in_forms_and_hidden_required_fields_are_not_required()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync("Bugs", [
            ListsKit.Text("title", "Title", required: true),
            ListsKit.Select("kind", "Kind", "bug", "idea"),
            new() { Key = "steps", Label = "Steps to reproduce", Type = FieldTypes.Textarea, Required = true,
                    Visibility = RuleGroups.ToModel(RuleGroupNode.AllOf(RuleConditionNode.Of("kind", RuleOps.Eq, "bug"))) },
        ]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var form = detail.OpenAddRow();
        Assert.False(form["steps"]!.IsVisible);

        form.Set("title", "Dark mode");
        form.Set("kind", "Idea");
        Assert.False(form["steps"]!.IsVisible);
        Assert.NotNull(await detail.SubmitNewRowAsync()); // steps hidden → not required

        detail.OpenAddRow();
        detail.NewRow!.Set("title", "Crash");
        detail.NewRow.Set("kind", "bug");
        Assert.True(detail.NewRow["steps"]!.IsVisible);
        Assert.True(detail.NewRow["steps"]!.IsRequired);
        Assert.Null(await detail.SubmitNewRowAsync());
        Assert.Equal("This field is required.", detail.NewRow["steps"]!.Error);
        detail.NewRow.Set("steps", "Open the app");
        Assert.NotNull(await detail.SubmitNewRowAsync());
        Assert.Equal(2, detail.Rows.Count);

        // The rule builder edits the rule in the Fields window.
        var editor = await detail.OpenFieldsEditorAsync();
        var steps = editor.Fields.First(f => f.Key == "steps");
        Assert.True(steps.HasVisibilityRule);
        Assert.Equal("Kind is bug", steps.Visibility.Summary);
        var group = steps.Visibility.Root.AddGroupItem();
        group.IsAny = true;
        steps.Visibility.AddCondition("title", RuleOps.Contains, "crash", group);
        steps.Visibility.AddCondition("title", RuleOps.Empty, null, group);
        editor.Selected = steps;
        Assert.True(await editor.SaveAsync());
        var saved = (await app.Lists().GetFieldsAsync(list.Id)).Data.First(f => f.Key == "steps");
        Assert.Equal("""{"all":[{"field":"kind","op":"eq","value":"bug"},{"any":[{"field":"title","op":"contains","value":"crash"},{"field":"title","op":"empty"}]}]}""",
            RuleGroups.ToJsonString(RuleGroups.FromModel(saved.Visibility)!));
        await detail.CloseAsync();
    }
}
