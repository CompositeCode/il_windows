using System.Text.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.E2E.Support;

namespace InterlinedList.E2E.Lists;

public sealed class ListViewsTests
{
    private static IEnumerable<object> Sixty() => Enumerable.Range(1, 60).Select(i => (object)new
    {
        name = $"Task {i:00}",
        status = i % 3 == 0 ? "done" : i % 3 == 1 ? "todo" : "doing",
        points = i,
        due = $"2027-01-{(i % 28) + 1:00}",
    });

    [Fact]
    public async Task Numbered_pages_show_the_total_and_filter_sort_search_run_on_the_server()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: Sixty());
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        Assert.Equal(50, detail.Rows.Count);
        detail.PageSize = 25;
        Assert.True(await detail.GoToPageAsync(0));
        Assert.Equal(60, detail.TotalCount);
        Assert.Equal("60 rows", detail.TotalText);
        Assert.Equal(3, detail.PageCount);
        Assert.Equal("Page 1 of 3", detail.PageText);
        Assert.True(await detail.NextPageAsync());
        Assert.True(await detail.NextPageAsync());
        Assert.Equal("Task 51", detail.Rows[0].Str("name"));
        Assert.Equal(10, detail.Rows.Count);
        Assert.False(detail.CanGoNext);
        Assert.Contains(app.Requests("GET", $"/v1/lists/{list.Id}/rows"), r => r.Query.Contains("offset=50") && r.Query.Contains("include=total"));
        Assert.True(await detail.PreviousPageAsync());
        Assert.Equal("Task 26", detail.Rows[0].Str("name"));
        Assert.False(detail.IsKeysetMode);

        // One sort key.
        Assert.True(await detail.SortByAsync("points", descending: true));
        Assert.Equal("Task 60", detail.Rows[0].Str("name"));
        Assert.Equal(0, detail.PageIndex);
        Assert.Contains(app.Requests("GET", $"/v1/lists/{list.Id}/rows"), r => r.Query.Contains("sort=points%3Adesc"));

        // Filter built with the rule builder.
        detail.FilterBuilder.AddCondition("status", RuleOps.Eq, "Done");
        detail.FilterBuilder.AddCondition("points", RuleOps.Gte, "30");
        Assert.True(await detail.ApplyFilterAsync());
        Assert.Equal(11, detail.TotalCount); // 30,33,…,60
        Assert.Equal("Status is Done and Points is at least 30", detail.FilterSummary);
        Assert.All(detail.Rows, r => Assert.Equal("done", r.Str("status")));
        var filtered = app.Requests("GET", $"/v1/lists/{list.Id}/rows").Last();
        Assert.Contains(Uri.EscapeDataString("""{"all":[{"field":"status","op":"eq","value":"done"},{"field":"points","op":"gte","value":30}]}"""), filtered.Query);

        // Search on top of the filter.
        detail.SearchText = "task 4";
        Assert.True(await detail.SearchAsync());
        Assert.Equal(["Task 48", "Task 45", "Task 42"], detail.Rows.Select(r => r.Str("name")));
        detail.SearchText = null;
        Assert.True(await detail.ClearFilterAsync());
        Assert.Equal(60, detail.TotalCount);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Views_are_created_forked_and_made_default()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: Sixty());
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        var grid = detail.CurrentView!;
        Assert.Equal("shared", grid.Scope);
        Assert.True(grid.IsDefault);

        // A personal view from the current state: filter, sort and a hidden column.
        detail.FilterBuilder.AddCondition("status", RuleOps.Eq, "todo");
        await detail.ApplyFilterAsync();
        await detail.SortByAsync("points", descending: true);
        detail.HideColumn("email");
        var mine = await detail.CreateViewAsync("My todo");
        Assert.NotNull(mine);
        Assert.Equal("personal", mine!.Scope);
        Assert.Equal(mine.Id, detail.CurrentView!.Id);
        Assert.Contains(detail.PersonalViews, v => v.Id == mine.Id);
        Assert.Equal(20, detail.TotalCount); // the view's filter applies via view_id
        Assert.Equal("Task 58", detail.Rows[0].Str("name"));
        Assert.DoesNotContain(detail.Columns, c => c.Key == "email");
        Assert.Contains(app.Requests("GET", $"/v1/lists/{list.Id}/rows"), r => r.Query.Contains("view_id=" + mine.Id));

        // Fork the shared view into a personal one; make it my default.
        var fork = await detail.ForkViewAsync(grid);
        Assert.Equal(grid.Id, fork!.ForkedFrom);
        Assert.True(await detail.MakeMyDefaultAsync(fork));
        Assert.Contains("\"default_view_id\":\"" + fork.Id + "\"", app.Requests("PUT", $"/v1/lists/{list.Id}/views/prefs").Last().Body);

        // Shared views need manager+; the owner can make one the default for everyone.
        var board = await detail.CreateViewAsync("Board", "kanban", shared: true);
        Assert.True(await detail.MakeDefaultForEveryoneAsync(board!));
        var views = await app.Lists().GetViewsAsync(list.Id);
        Assert.True(views.Data.Single(v => v.Id == board!.Id).IsDefault);
        Assert.False(views.Data.Single(v => v.Id == grid.Id).IsDefault);
        Assert.False(await detail.MakeDefaultForEveryoneAsync(fork));

        // Reopening uses my default view.
        await detail.CloseAsync();
        var again = await app.OpenAsync(list.Id, waitForRealtime: false);
        Assert.Equal(fork.Id, again.CurrentView!.Id);

        // A viewer can't create shared views, but can create personal ones.
        app.Store().Grant(list.Id, app.Server.Grace.Id, "editor");
        await using var grace = await app.SignInOtherAsync(app.Server.Grace);
        var graceDetail = grace.Get<Presentation.Lists.ListDetailViewModel>();
        await graceDetail.OnNavigatedToAsync(list.Id);
        Assert.Null(await graceDetail.CreateViewAsync("Team", shared: true));
        Assert.Contains("managers", graceDetail.ErrorMessage);
        Assert.False(graceDetail.CanEditCurrentView); // the shared default
        Assert.NotNull(await graceDetail.CreateViewAsync("Grace's"));
        app.Dialogs.Answer(true);
        Assert.True(await again.DeleteViewAsync(again.PersonalViews.First(v => v.Name == "My todo")));
        Assert.DoesNotContain(again.PersonalViews, v => v.Name == "My todo");
        await again.CloseAsync();
        await graceDetail.CloseAsync();
    }

    [Fact]
    public async Task Kanban_columns_count_with_their_own_requests_and_moving_a_card_updates_the_field()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync(rows: Sixty());
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        await detail.CreateViewAsync("Board", "kanban");
        var kanban = detail.Kanban!;
        Assert.Equal("status", kanban.FieldKey);
        Assert.Equal(["Todo", "Doing", "Done", "No status"], kanban.Columns.Select(c => c.Label));
        Assert.Equal([20L, 20L, 20L, 0L], kanban.Columns.Select(c => c.Total));
        Assert.Equal(20, kanban.Columns[0].Cards.Count);
        var columnRequests = app.Requests("GET", $"/v1/lists/{list.Id}/rows").Where(r => r.Query.Contains("include=total") && r.Query.Contains("filter=")).ToList();
        Assert.True(columnRequests.Count >= 4);

        var card = kanban.Columns[0].Cards[0];
        Assert.True(await kanban.MoveCardAsync(card, kanban.Columns[2]));
        Assert.Equal("done", (await app.Lists().GetRowAsync(list.Id, card.Id)).Data["status"].GetString());
        Assert.Equal(19, kanban.Columns[0].Total);
        Assert.Equal(21, kanban.Columns[2].Total);
        Assert.Contains(card, kanban.Columns[2].Cards);

        // Within a column: position.
        var done = kanban.Columns[2];
        var last = done.Cards[^1];
        Assert.True(await kanban.MoveCardAsync(last, done, done.Cards[0]));
        Assert.Same(last, done.Cards[0]);
        Assert.Contains("\"before_id\"", app.Requests("PUT", $"/v1/lists/{list.Id}/rows/").Last().Body);

        // To "No status" clears the field.
        Assert.True(await kanban.MoveCardAsync(done.Cards[1], kanban.Columns[3]));
        Assert.Equal(1, kanban.Columns[3].Total);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Calendar_places_rows_by_date_and_dragging_reschedules()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync("Events", [
            ListsKit.Text("name", "Name", required: true),
            ListsKit.Of("when", "When", FieldTypes.DateTime),
        ], rows: [
            new { name = "Launch", when = "2027-03-10T12:00:00Z" },
            new { name = "Retro", when = "2027-03-24T12:00:00Z" },
            new { name = "Later", when = "2027-05-03T12:00:00Z" },
        ]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);
        await detail.CreateViewAsync("Calendar", "calendar");
        var calendar = detail.Calendar!;
        await calendar.GoToMonthAsync(2027, 3);
        Assert.Equal(42, calendar.Days.Count);
        var launchDay = calendar.Days.First(d => d.Items.Any(i => i.Str("name") == "Launch"));
        Assert.Equal(new DateOnly(2027, 3, 10), launchDay.Date);
        Assert.DoesNotContain(calendar.Days.SelectMany(d => d.Items), i => i.Str("name") == "Later");

        var launch = launchDay.Items.Single();
        Assert.True(await calendar.RescheduleAsync(launch, new DateOnly(2027, 3, 12)));
        var saved = await app.Lists().GetRowAsync(list.Id, launch.Id);
        var when = FieldValues.ParseDateTime(saved.Data["when"].GetString()!)!.Value;
        Assert.Equal(new DateTime(2027, 3, 12), when.Date);
        Assert.Contains(calendar.Day(new DateOnly(2027, 3, 12))!.Items, i => i.Id == launch.Id);
        Assert.Empty(launchDay.Items);

        await calendar.NextMonthAsync();
        await calendar.NextMonthAsync();
        Assert.Contains(calendar.Days.SelectMany(d => d.Items), i => i.Str("name") == "Later");
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Gallery_and_tree_views_use_their_fields()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync("Org", [ListsKit.Text("name", "Name", required: true), ListsKit.Of("photo", "Photo", FieldTypes.Image)]);
        var fields = await app.Lists().GetFieldsAsync(list.Id);
        await app.Lists().AddFieldAsync(list.Id, new Field { Key = "manager", Label = "Manager", Type = FieldTypes.ListRef, DisplayOrder = 2, Validation = new FieldValidation { ListId = list.Id } }, fields.SchemaVersion);
        var ceo = await app.Lists().CreateRowAsync(list.Id, ListsKit.Row(new { name = "Ceo" }));
        var cto = await app.Lists().CreateRowAsync(list.Id, ListsKit.Row(new { name = "Cto", manager = ceo.Id }));
        var dev = await app.Lists().CreateRowAsync(list.Id, ListsKit.Row(new { name = "Dev", manager = cto.Id }));
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        await detail.CreateViewAsync("Chart", "tree");
        var tree = detail.Tree!;
        Assert.Equal("manager", tree.ParentField!.Key);
        var root = Assert.Single(tree.Roots);
        Assert.Equal("Ceo", root.Title);
        Assert.Equal("Dev", root.Children.Single().Children.Single().Title);
        Assert.False(await tree.ReparentAsync(tree.Find(ceo.Id)!, tree.Find(dev.Id)));
        Assert.True(await tree.ReparentAsync(tree.Find(dev.Id)!, null));
        Assert.Equal(2, tree.Roots.Count);

        await detail.CreateViewAsync("Faces", "gallery");
        var gallery = detail.Gallery!;
        Assert.Equal("photo", gallery.CoverField!.Key);
        Assert.Equal(3, gallery.Cards.Count);
        Assert.All(gallery.Cards, c => Assert.False(c.HasCover));
        await detail.CloseAsync();
    }
}
