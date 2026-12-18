using System.Text;
using InterlinedList.Core.Lists;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Lists;

namespace InterlinedList.E2E.Lists;

public sealed class ListRowsTests
{
    [Fact]
    public async Task Add_row_validates_and_add_another_keeps_the_form_open()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync();
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        var form = detail.OpenAddRow();
        detail.AddAnother = true;
        form.Set("email", "not an email");
        form.Set("due", "next tuesday-ish");
        Assert.Null(await detail.SubmitNewRowAsync());
        Assert.Equal("This field is required.", form["name"]!.Error);
        Assert.Equal("Enter an email address.", form["email"]!.Error);
        Assert.Equal("Enter a date (YYYY-MM-DD).", form["due"]!.Error);
        Assert.Empty(app.Requests("POST", $"/v1/lists/{list.Id}/rows"));

        form.Set("name", "Write tests");
        form.Set("email", "ada@example.com");
        form.Set("due", "2027-02-01");
        form.Set("status", "Doing");
        form.Set("points", "3");
        form.Set("done", "no");
        var created = await detail.SubmitNewRowAsync();
        Assert.NotNull(created);
        Assert.Equal("doing", created!.Data["status"].GetString());
        Assert.False(created.Data["done"].GetBoolean());
        Assert.Same(form, detail.NewRow); // Add another
        Assert.Equal("", form["name"]!.EditText);

        form.Set("name", "Second");
        Assert.NotNull(await detail.SubmitNewRowAsync());
        detail.AddAnother = false;
        form.Set("name", "Third");
        Assert.NotNull(await detail.SubmitNewRowAsync());
        Assert.Null(detail.NewRow);
        Assert.Equal(3, detail.Rows.Count);

        // Insert after the first row: created, then moved (after_id on create is ignored).
        detail.OpenAddRow(detail.Rows[0]);
        detail.NewRow!.Set("name", "Inserted");
        Assert.NotNull(await detail.SubmitNewRowAsync());
        Assert.Equal(["Write tests", "Inserted", "Second", "Third"], detail.Rows.Select(r => r.Str("name")));
        Assert.Single(app.Requests("PUT", $"/v1/lists/{list.Id}/rows/"));
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Cells_edit_inline_with_type_validation_and_if_match()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "Ada", points = 1 }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var row = detail.Rows[0];

        Assert.False(await detail.EditCellAsync(row, "points", "lots"));
        Assert.Equal("Enter a number.", row.Cell("points")!.Error);
        Assert.False(await detail.EditCellAsync(row, "name", ""));
        Assert.Equal("This field is required.", row.Cell("name")!.Error);
        Assert.Empty(app.Requests("PATCH", $"/v1/lists/{list.Id}/rows/"));

        Assert.True(await detail.EditCellAsync(row, "points", "8"));
        var patch = app.Requests("PATCH", $"/v1/lists/{list.Id}/rows/").Single();
        Assert.Equal("W/\"1\"", patch.Headers["If-Match"]);
        Assert.Contains("\"changes\":{\"points\":8}", patch.Body);
        Assert.Contains("\"expect\":{\"points\":1}", patch.Body);
        Assert.Equal(2, row.Version);
        Assert.Equal("8", row.Cell("points")!.Display);

        // Typed editors: three-state checkbox, date picker, select.
        var done = row.Cell("done")!;
        done.BeginEdit();
        done.BoolValue = true;
        Assert.True(await detail.CommitCellAsync(done));
        Assert.Equal("Yes", done.Display);
        var due = row.Cell("due")!;
        due.BeginEdit();
        due.DateValue = new DateTimeOffset(2027, 5, 6, 0, 0, 0, TimeSpan.Zero);
        Assert.True(await detail.CommitCellAsync(due));
        Assert.Equal("2027-05-06", row.Str("due"));
        var status = row.Cell("status")!;
        status.BeginEdit();
        status.OptionValue = "done";
        Assert.True(await detail.CommitCellAsync(status));
        Assert.Equal("Done", status.Display);
        // Clearing an optional value sends null.
        Assert.True(await detail.EditCellAsync(row, "due", ""));
        Assert.Null(row.ValueOf("due"));
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Pasting_spreadsheet_rows_batches_them_and_undo_reverts()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "Existing" }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        // A header row maps columns by label; the first line fills the anchor row, the rest are new rows.
        var tsv = "Name\tPoints\tStatus\r\nRenamed\t5\tDone\r\nNew one\t2\ttodo\r\n\"Multi\nline\"\t3\tDoing\r\n";
        Assert.True(await detail.PasteAsync(tsv, detail.Rows[0], "name"));
        Assert.Equal(["Renamed", "New one", "Multi\nline"], detail.Rows.Select(r => r.Str("name")));
        Assert.Equal("done", detail.Rows[0].Str("status"));
        var batch = app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch").Single(r => r.Path.EndsWith(":batch"));
        Assert.False(string.IsNullOrEmpty(batch.Headers["Idempotency-Key"]));
        Assert.True(detail.CanUndoPaste);

        Assert.True(await detail.UndoPasteAsync());
        Assert.False(detail.CanUndoPaste);
        Assert.Equal(["Existing"], detail.Rows.Select(r => r.Str("name")));
        Assert.Null(detail.Rows[0].ValueOf("points"));
        Assert.Single(app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch-delete"));

        // All or nothing: one bad value and nothing is written.
        Assert.False(await detail.PasteAsync("Fine\t1\nBad\tlots\n"));
        Assert.Contains(detail.PasteErrors, e => e.Contains("Line 2") && e.Contains("Status"));
        Assert.Single(app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch").Where(r => r.Path.EndsWith(":batch")));
        Assert.False(await detail.PasteAsync("\t5\n"));
        Assert.Contains(detail.PasteErrors, e => e.Contains("required"));
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Large_pastes_go_in_batches_of_500()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync();
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var tsv = string.Concat(Enumerable.Range(1, 520).Select(i => $"Row {i}\t{i}\n"));
        detail.Columns.Move(detail.Columns.ToList().FindIndex(c => c.Key == "points"), 1); // Name, Points, …
        Assert.True(await detail.PasteAsync(tsv));
        var batches = app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch").Where(r => r.Path.EndsWith(":batch")).ToList();
        Assert.Equal(2, batches.Count);
        Assert.NotEqual(batches[0].Headers["Idempotency-Key"], batches[1].Headers["Idempotency-Key"]);
        Assert.Equal(520, detail.TotalCount);
        Assert.Equal(520, detail.LastPaste!.CreatedRowIds.Count);
        Assert.True(await detail.UndoPasteAsync());
        Assert.Equal(2, app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch-delete").Count());
        Assert.Equal(0, detail.TotalCount);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Import_csv_into_a_list_uses_the_column_mapping()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync();
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        app.Files.QueueFile("tasks.csv", Encoding.UTF8.GetBytes("Task,Score,Ignored,Status\nShip it,5,x,Done\nTest it,3,y,todo\n"));

        var import = await detail.StartImportAsync();
        Assert.NotNull(import);
        Assert.Equal(2, import!.RowCount);
        Assert.Equal("status", import.Mappings.Single(m => m.Column == "Status").FieldKey); // auto-mapped by label
        Assert.Null(import.Mappings.Single(m => m.Column == "Task").FieldKey);
        import.Map("Task", "name");
        import.Map("Score", "points");
        Assert.True(await import.ImportAsync());

        var request = app.Requests("POST", $"/v1/lists/{list.Id}/import").Single();
        Assert.Contains("\"mapping\":{\"Task\":\"name\",\"Score\":\"points\",\"Status\":\"status\"}", request.Body);
        Assert.Empty(app.Requests("POST", "/v1/imports"));
        await TestApp.Eventually(() => detail.Rows.Count == 2);
        Assert.Equal("Imported 2 row(s).", detail.StatusMessage);
        Assert.Equal(5, detail.RowNamed("Ship it").ValueOf("points")!.Value.GetInt32());

        // All or nothing: a bad value rejects the whole file with row details.
        app.Files.QueueFile("bad.csv", Encoding.UTF8.GetBytes("Name,Points\nOk,1\nBad,many\n"));
        var bad = (await detail.StartImportAsync())!;
        Assert.False(await bad.ImportAsync());
        Assert.Contains(bad.RowErrors, e => e.StartsWith("Row 2") && e.Contains("Points"));
        Assert.Equal(2, (await app.Lists().GetRowsAsync(list.Id, new Api.Clients.RowsQuery { IncludeTotal = true })).PageInfo.Total);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Rows_delete_in_bulk_restore_and_move_with_alt_arrows()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "A" }, new { name = "B" }, new { name = "C" }, new { name = "D" }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        Assert.True(await detail.MoveRowDownAsync(detail.RowNamed("A")));
        Assert.Equal(["B", "A", "C", "D"], detail.Rows.Select(r => r.Str("name")));
        Assert.True(await detail.MoveRowUpAsync(detail.RowNamed("D")));
        Assert.Equal(["B", "A", "D", "C"], detail.Rows.Select(r => r.Str("name")));
        var move = app.Requests("PUT", $"/v1/lists/{list.Id}/rows/").Last();
        Assert.Contains("\"before_id\"", move.Body);
        Assert.StartsWith("W/", move.Headers["If-Match"]);
        await detail.RefreshAsync(); // the server agrees on the order
        Assert.Equal(["B", "A", "D", "C"], detail.Rows.Select(r => r.Str("name")));

        detail.RowNamed("A").IsSelected = true;
        detail.RowNamed("C").IsSelected = true;
        app.Dialogs.Answer(true);
        Assert.True(await detail.DeleteSelectedAsync());
        Assert.Equal(["B", "D"], detail.Rows.Select(r => r.Str("name")));
        Assert.Equal(2, detail.RecentlyDeleted.Count);
        Assert.Contains("\"row_ids\"", app.Requests("POST", $"/v1/lists/{list.Id}/rows:batch-delete").Single().Body);

        Assert.True(await detail.RestoreRowAsync(detail.RecentlyDeleted.First(r => r.Str("name") == "A")));
        Assert.Equal(["B", "A", "D"], detail.Rows.Select(r => r.Str("name")));
        Assert.Single(detail.RecentlyDeleted);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Row_details_show_history_and_restore_a_version()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "Draft", points = 1 }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var row = detail.Rows[0];
        Assert.True(await detail.EditCellAsync(row, "name", "Final"));
        Assert.True(await detail.EditCellAsync(row, "points", "9"));

        var details = (await detail.OpenRowDetailsAsync(row))!;
        Assert.Equal(3, details.History.Count);
        Assert.Equal("Points: 1 → 9", details.History[0].Summary);
        Assert.Equal("Name: Draft → Final", details.History[1].Summary);
        Assert.Equal("Created the row", details.History[2].Summary);

        Assert.True(await details.RestoreVersionAsync(details.History[2]));
        Assert.Equal("Draft", row.Str("name"));
        Assert.Equal(1, row.ValueOf("points")!.Value.GetInt32());
        Assert.Equal(4, details.History.Count);
        Assert.Equal("Draft", details.Form["name"]!.EditText);

        // The details form saves only the changed fields.
        details.Form.Set("points", "4");
        Assert.True(await details.SaveAsync());
        Assert.Contains("\"changes\":{\"points\":4}", app.Requests("PATCH", $"/v1/lists/{list.Id}/rows/").Last().Body);
        details.Form.Set("email", "nope");
        Assert.False(await details.SaveAsync());
        Assert.Equal("Enter an email address.", details.Form["email"]!.Error);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Image_cells_upload_for_list_cells()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync("Photos", [
            ListsKit.Text("name", "Name", required: true),
            ListsKit.Of("photo", "Photo", FieldTypes.Image),
            new Core.Models.Field { Key = "files", Label = "Files", Type = FieldTypes.File, Validation = new Core.Models.FieldValidation { Multiple = true } },
        ], rows: [new { name = "Cat" }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var row = detail.Rows[0];

        app.Files.QueueFile("cat.png", [0x89, 0x50, 0x4E, 0x47]);
        Assert.True(await detail.UploadCellAsync(row.Cell("photo")!));
        Assert.StartsWith("md_", row.Str("photo"));
        Assert.Contains("\"purpose\":\"list_cell\"", app.Requests("POST", "/v1/media/uploads").Single().Body);

        app.Files.QueueFile("a.pdf", [1, 2, 3]);
        app.Files.QueueFile("b.pdf", [4, 5, 6]);
        Assert.True(await detail.UploadCellAsync(row.Cell("files")!));
        Assert.True(await detail.UploadCellAsync(row.Cell("files")!));
        Assert.Equal(2, row.ValueOf("files")!.Value.GetArrayLength());
        Assert.False(await detail.UploadCellAsync(row.Cell("name")!));
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Row_comments_support_mentions_edit_and_delete()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "Talk" }]);
        app.Store().Grant(list.Id, app.Server.Grace.Id, "editor");
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var details = (await detail.OpenRowDetailsAsync(detail.Rows[0]))!;

        details.NewComment = "Can you check this, @grace?";
        Assert.Equal(["grace"], details.NewCommentMentions);
        Assert.True(await details.AddCommentAsync());
        var comment = Assert.Single(details.Comments);
        Assert.Equal("ada", comment.Author.Handle);
        Assert.Contains(app.Server.Realtime.Published, p => p.Channel == "user/" + app.Server.Grace.Usr && p.Json.Contains("list_mention"));

        Assert.True(await details.EditCommentAsync(comment, "Checked by @grace"));
        Assert.NotNull(details.Comments[0].EditedAt);
        Assert.True(await details.DeleteCommentAsync(details.Comments[0]));
        Assert.Empty(details.Comments);
        Assert.Empty((await app.Lists().GetCommentsAsync(list.Id, detail.Rows[0].Id)).Data);
        await detail.CloseAsync();
    }
}
