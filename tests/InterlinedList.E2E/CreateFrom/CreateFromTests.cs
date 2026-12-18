using InterlinedList.Core.Links;
using InterlinedList.Core.Lists;
using InterlinedList.E2E.Lists;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints.Lists;
using InterlinedList.Presentation.CreateFrom;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.CreateFrom;

public sealed class CreateFromTests
{
    private static void SeedMessages(TestApp app, params (string Id, string Text)[] messages)
    {
        foreach (var (id, text) in messages)
            app.Store().Messages[id] = new FakeMessageSource(app.Server.Ada.Id, "ada", text, new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), ["ideas"]);
    }

    [Fact]
    public async Task Messages_become_a_list_after_editing_the_preview()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        SeedMessages(app, ("m_1", "Try the new tram line"), ("m_2", "Book the venue"), ("m_3", "Order 40 chairs"));
        var vm = app.Get<CreateFromViewModel>();
        await vm.OnNavigatedToAsync(CreateFromSource.Messages("m_1", "m_2", "m_3"));
        Assert.Equal("3 messages", vm.SourceDescription);
        Assert.Equal("list", vm.Target);
        Assert.True(vm.IsChoosing);

        Assert.True(await vm.PreviewAsync());
        Assert.True(vm.IsEditing);
        Assert.Empty(app.Store().Lists); // the preview creates nothing
        Assert.Equal(["content", "author", "posted_at", "link"], vm.Fields.Select(f => f.Key));
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(["ideas"], vm.Tags);

        // Edit: title, rename, hide, remove, add a column, edit a cell.
        vm.Title = "Event prep";
        vm.Field("content")!.Label = "Task";
        vm.Field("posted_at")!.IsShown = false;
        vm.RemoveField(vm.Field("link")!);
        vm.AddColumn("Done", FieldTypes.Boolean);
        vm.Rows[2]["done"]!.Text = "maybe";
        Assert.Equal(1, vm.MismatchCount);
        Assert.False(vm.CanCreate);
        Assert.Null(await vm.CreateAsync());
        vm.Rows[2]["done"]!.Text = "yes";
        Assert.True(vm.CanCreate);

        var result = await vm.CreateAsync();
        Assert.NotNull(result?.ListId);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        Assert.Equal(result!.ListId, app.Navigation.CurrentParameter);
        var request = app.Requests("POST", "/v1/materialize").Single(r => r.Path == "/v1/materialize");
        Assert.Contains("\"preview\":{\"title\":\"Event prep\"", request.Body);

        var list = await app.Lists().GetListAsync(result.ListId!);
        Assert.Equal("Event prep", list.Title);
        Assert.Equal(["content", "author", "posted_at", "done"], list.Fields!.Select(f => f.Key));
        Assert.Equal("Task", list.Fields![0].Label);
        Assert.True(list.Fields![2].Hidden);
        var rows = await app.Lists().GetRowsAsync(list.Id, new Api.Clients.RowsQuery());
        Assert.Equal(3, rows.Data.Count);
        Assert.True(rows.Data[2].Data["done"].GetBoolean());
        Assert.Equal(3, result.References.Count);
    }

    [Fact]
    public async Task A_list_becomes_a_document()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var source = await app.CreateListAsync("Groceries", rows: [new { name = "Apples", points = 3 }, new { name = "Pears" }]);
        var detail = await app.OpenAsync(source.Id, waitForRealtime: false);
        detail.CreateFromCommand.Execute(null);
        Assert.Equal(Pages.CreateFrom, app.Navigation.Current);
        var parameter = Assert.IsType<CreateFromSource>(app.Navigation.CurrentParameter);
        await detail.CloseAsync();

        var vm = app.Get<CreateFromViewModel>();
        await vm.OnNavigatedToAsync(parameter);
        Assert.Equal("document", vm.Target); // the natural result for a list
        Assert.True(await vm.PreviewAsync());
        Assert.Contains("| Apples |", vm.Markdown);
        Assert.Empty(vm.Fields);
        vm.Markdown = "# Groceries\n\n- Apples\n- Pears\n";
        var result = await vm.CreateAsync();
        Assert.NotNull(result!.DocumentId);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);
        Assert.Equal(new AppRoute.DocumentById(result.DocumentId!), app.Navigation.CurrentParameter);
        Assert.Equal("# Groceries\n\n- Apples\n- Pears\n", app.Store().Documents[result.DocumentId!].Markdown);
    }

    [Fact]
    public async Task A_selection_becomes_a_list_and_type_changes_are_checked()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var vm = app.Get<CreateFromViewModel>();
        vm.Start(CreateFromSource.Selection("| Task | Hours | Owner |\n| --- | --- | --- |\n| Paint | 3 | ada |\n| Sand | two | grace |\n", "d_1"));
        Assert.True(await vm.PreviewAsync());
        Assert.Equal(["task", "hours", "owner"], vm.Fields.Select(f => f.Key));
        Assert.Equal(FieldTypes.Text, vm.Field("hours")!.Type); // "two" isn't a number
        vm.Field("hours")!.Type = FieldTypes.Number;
        Assert.Equal(1, vm.MismatchCount);
        Assert.NotNull(vm.Rows[1]["hours"]!.Error);
        vm.Rows[1]["hours"]!.Text = "2";
        Assert.Equal(0, vm.MismatchCount);
        vm.Field("owner")!.Type = FieldTypes.Select; // options come from the column's values
        Assert.Equal(0, vm.MismatchCount);

        vm.Back();
        Assert.True(vm.IsChoosing);
        vm.Target = "list_and_document";
        Assert.True(await vm.PreviewAsync());
        Assert.True(vm.HasList && vm.HasDocument);
        vm.Field("hours")!.Type = FieldTypes.Number;
        vm.Rows[1]["hours"]!.Text = "2";
        var result = await vm.CreateAsync();
        Assert.NotNull(result!.ListId);
        Assert.NotNull(result.DocumentId);
        var rows = await app.Lists().GetRowsAsync(result.ListId!, new Api.Clients.RowsQuery());
        Assert.Equal(2, rows.Data[1].Data["hours"].GetInt32());
    }

    [Fact]
    public async Task A_message_draft_lands_in_drafts_and_free_limits_are_checked_first()
    {
        await using var app = await ListsKit.StartAsync(plan: "free", realtime: false);
        SeedMessages(app, ("m_9", "Ship the Windows app"));
        var vm = app.Get<CreateFromViewModel>();
        vm.Start(CreateFromSource.Messages("m_9"));
        vm.Target = "message";
        Assert.True(await vm.PreviewAsync());
        Assert.Contains("Ship the Windows app", vm.Message);
        vm.Message = "Highlights: we shipped.";
        var result = await vm.CreateAsync();
        Assert.NotNull(result!.DraftMessageId);
        Assert.Equal(Pages.Drafts, app.Navigation.Current);
        Assert.Contains(app.Store().Drafts, d => d.Text == "Highlights: we shipped.");

        // At the Free list limit, a list result is refused before the preview.
        await app.CreateListAsync("Only list");
        await app.Session.RefreshCapabilitiesAsync();
        vm.Start(CreateFromSource.Messages("m_9"));
        vm.Target = "list";
        Assert.False(await vm.PreviewAsync());
        Assert.Equal("Free plan: 1 of 1 lists used — Upgrade to create another.", vm.ErrorMessage);
        Assert.Empty(app.Requests("POST", "/v1/materialize/preview").Where(r => r.Body!.Contains("\"target\":\"list\"")));
    }
}
