using System.Text.Json;
using InterlinedList.Core.Lists;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Lists;

namespace InterlinedList.E2E.Lists;

public sealed class ListCollaborationTests
{
    private static Dictionary<string, JsonElement> D(object o) => ListsKit.Row(o);

    [Fact]
    public async Task Edit_conflicts_resolve_per_field_keep_mine_take_theirs_or_merge()
    {
        // No realtime: Ada's copy must stay stale while Grace edits.
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: [new { name = "Plan", points = 1, email = "a@example.com" }]);
        app.Store().Grant(list.Id, app.Server.Grace.Id, "editor");
        await using var grace = await app.SignInOtherAsync(app.Server.Grace);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var row = detail.Rows[0];

        // Grace changes name and points while Ada's copy is still version 1.
        var server = await grace.Lists.GetRowAsync(list.Id, row.Id);
        await grace.Lists.UpdateRowAsync(list.Id, row.Id, D(new { name = "Plan B", points = 2 }), D(new { name = "Plan", points = 1 }), server.Version);

        // A stale If-Match on a key nobody else touched still merges.
        Assert.True(await detail.EditCellAsync(row, "email", "ada@example.com"));
        Assert.Null(detail.PendingConflict);
        Assert.Equal(3, row.Version);
        Assert.Equal("Plan B", row.Str("name")); // the merged row comes back

        // Now Ada and Grace both change name and points.
        await grace.Lists.UpdateRowAsync(list.Id, row.Id, D(new { name = "Grace's plan", points = 5 }), null, null);
        Assert.False(await detail.SaveChangesAsync(row, D(new { name = "Ada's plan", points = 7, done = true })));
        var conflict = detail.PendingConflict!;
        Assert.Equal(["name", "points"], conflict.Items.Select(i => i.Key).Order());
        var name = conflict["name"]!;
        Assert.Equal("Plan B", name.BaseText);
        Assert.Equal("Ada's plan", name.MineText);
        Assert.Equal("Grace's plan", name.TheirsText);
        Assert.True(name.CanMerge);
        Assert.False(conflict["points"]!.CanMerge);

        name.Choice = ConflictChoice.Merge;
        name.MergedText = "Grace's plan + Ada's plan";
        conflict["points"]!.Choice = ConflictChoice.TakeTheirs;
        Assert.True(await detail.ResolveConflictAsync());
        Assert.Null(detail.PendingConflict);
        var saved = await app.Lists().GetRowAsync(list.Id, row.Id);
        Assert.Equal("Grace's plan + Ada's plan", saved.Data["name"].GetString());
        Assert.Equal(5, saved.Data["points"].GetInt32());         // theirs
        Assert.True(saved.Data["done"].GetBoolean());              // my non-conflicting change kept
        Assert.Equal(saved.Version, row.Version);

        // Keep mine overwrites theirs.
        await grace.Lists.UpdateRowAsync(list.Id, row.Id, D(new { points = 10 }), null, null);
        Assert.False(await detail.EditCellAsync(row, "points", "11"));
        detail.PendingConflict!.ChooseAll(ConflictChoice.KeepMine);
        Assert.True(await detail.ResolveConflictAsync());
        Assert.Equal(11, (await app.Lists().GetRowAsync(list.Id, row.Id)).Data["points"].GetInt32());

        // Discard takes the current row.
        await grace.Lists.UpdateRowAsync(list.Id, row.Id, D(new { points = 20 }), null, null);
        Assert.False(await detail.EditCellAsync(row, "points", "21"));
        detail.DiscardConflict();
        Assert.Equal(20, row.ValueOf("points")!.Value.GetInt32());
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Rows_changed_by_someone_else_update_live()
    {
        await using var app = await ListsKit.StartAsync();
        var list = await app.CreateListAsync(rows: [new { name = "One" }, new { name = "Two" }]);
        app.Store().Grant(list.Id, app.Server.Grace.Id, "editor");
        await using var grace = await app.SignInOtherAsync(app.Server.Grace);
        var detail = await app.OpenAsync(list.Id);
        var one = detail.RowNamed("One");

        await grace.Lists.UpdateRowAsync(list.Id, one.Id, D(new { status = "done" }), null, null);
        await TestApp.Eventually(() => one.Str("status") == "done", what: "row.updated to refresh the row");
        Assert.Equal(2, one.Version);
        Assert.True(one.IsHighlighted);
        Assert.Contains(app.Requests("GET", $"/v1/lists/{list.Id}/rows/{one.Id}"), r => r.UserId == app.Server.Ada.Id);

        await grace.Lists.CreateRowAsync(list.Id, D(new { name = "Three" }));
        await TestApp.Eventually(() => detail.Rows.Count == 3, what: "row.created to add the row");

        await grace.Lists.DeleteRowAsync(list.Id, detail.RowNamed("Two").Id);
        await TestApp.Eventually(() => detail.Rows.Count == 2, what: "row.deleted to remove the row");

        await grace.Lists.CreateRowsAsync(list.Id, [D(new { name = "Four" }), D(new { name = "Five" })], Guid.NewGuid().ToString());
        await TestApp.Eventually(() => detail.Rows.Count == 4, what: "bulk row.created to re-read the page");

        // Schema and view changes re-read the fields and views.
        var fields = await grace.Lists.GetFieldsAsync(list.Id);
        await grace.Lists.AddFieldAsync(list.Id, ListsKit.Of("notes", "Notes", FieldTypes.Textarea), fields.SchemaVersion);
        await TestApp.Eventually(() => detail.Fields.Any(f => f.Key == "notes"), what: "schema.changed");
        Assert.Contains(detail.Columns, c => c.Key == "notes");

        app.Store().Grant(list.Id, app.Server.Grace.Id, "manager");
        await grace.Lists.CreateViewAsync(list.Id, new Api.Clients.ViewInput { Name = "Shared board", Kind = "kanban", Scope = "shared" });
        await TestApp.Eventually(() => detail.SharedViews.Any(v => v.Name == "Shared board"), what: "view.changed");
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Presence_shows_who_is_on_which_row_and_leaves_cleanly()
    {
        await using var app = await ListsKit.StartAsync();
        var list = await app.CreateListAsync(rows: [new { name = "One" }, new { name = "Two" }]);
        app.Store().Grant(list.Id, app.Server.Grace.Id, "viewer");
        await using var grace = await app.SignInOtherAsync(app.Server.Grace, realtime: true);

        var adaView = await app.OpenAsync(list.Id);
        var graceView = grace.Get<ListDetailViewModel>();
        await graceView.OnNavigatedToAsync(list.Id);
        await ListsKit.WaitForChannelAsync(app.Server, grace.Session, "list/" + list.Id);

        // Grace's heartbeat arrives; Ada announces herself back to the newcomer.
        await TestApp.Eventually(() => adaView.Peers.Any(p => p.Name == "Grace Hopper"), TimeSpan.FromSeconds(10), "Grace's presence");
        await TestApp.Eventually(() => graceView.Peers.Any(p => p.Name == "Ada Lovelace"), TimeSpan.FromSeconds(10), "Ada's presence");

        // Focus changes are published (throttled to one per 2 s) and shown on row headers.
        var two = graceView.RowNamed("Two");
        graceView.FocusCell(two, "name");
        await TestApp.Eventually(() => adaView.RowNamed("Two").Viewers == "Grace Hopper", TimeSpan.FromSeconds(10), "focus on row Two");
        Assert.Equal("Grace Hopper", adaView.RowNamed("Two").Cell("name")!.FocusedBy);
        Assert.Null(adaView.RowNamed("One").Viewers);
        Assert.All(app.Server.Realtime.Published.Where(p => p.Channel == $"list/{list.Id}/presence"),
            p => Assert.Contains("\"type\":\"presence\"", p.Json));

        // Leaving publishes left: true.
        graceView.OnNavigatedFrom();
        await TestApp.Eventually(() => adaView.Peers.Count == 0, TimeSpan.FromSeconds(10), "Grace to leave");
        Assert.Contains(app.Server.Realtime.Published, p => p.Channel == $"list/{list.Id}/presence" && p.Json.Contains("\"left\":true"));
        Assert.Null(adaView.RowNamed("Two").Viewers);
        await adaView.CloseAsync();
    }

    [Fact]
    public async Task Reconnecting_catches_up_over_rest()
    {
        await using var app = await ListsKit.StartAsync();
        var list = await app.CreateListAsync(rows: [new { name = "One" }]);
        var detail = await app.OpenAsync(list.Id);

        // A change made while the socket is down isn't replayed; the catch-up re-reads the rows.
        app.Server.Realtime.DropAll();
        await app.Lists().CreateRowAsync(list.Id, D(new { name = "Missed" }));
        await TestApp.Eventually(() => detail.Rows.Count == 2, TimeSpan.FromSeconds(15), "catch-up after reconnect");
        await detail.CloseAsync();
    }
}
