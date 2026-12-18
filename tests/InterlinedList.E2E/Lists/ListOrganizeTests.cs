using System.Text;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Lists;

public sealed class ListOrganizeTests
{
    [Fact]
    public async Task Folders_are_created_renamed_moved_and_deleted_keeping_or_deleting_contents()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        var work = await workspace.CreateFolderAsync("Work");
        var archive = await workspace.CreateFolderAsync("Archive");
        Assert.Null(await workspace.CreateFolderAsync("work")); // unique within the parent
        Assert.Contains("already a folder", workspace.ErrorMessage);
        Assert.Null(await workspace.CreateFolderAsync(new string('x', 81)));
        var projects = await workspace.CreateFolderAsync("Projects", work!.Id);
        Assert.Equal(2, workspace.Folders.Count);
        Assert.Equal("Projects", workspace.FindFolder(work.Id)!.Children.Single().Name);

        var a = await app.CreateListAsync("A");
        var b = await app.CreateListAsync("B");
        await workspace.MoveListToFolderAsync(a, projects!.Id);
        await workspace.MoveListToFolderAsync(b, work.Id);
        Assert.True(await workspace.RenameFolderAsync(workspace.FindFolder(work.Id)!, "Office"));
        Assert.Equal("Office", workspace.FindFolder(work.Id)!.Name);
        Assert.True(await workspace.MoveFolderAsync(workspace.FindFolder(projects.Id)!, archive!.Id));
        Assert.Equal("Projects", workspace.FindFolder(archive.Id)!.Children.Single().Name);

        // The folder filter.
        Assert.True(await workspace.SelectFolderAsync(workspace.FindFolder(projects.Id)));
        Assert.Equal(["A"], workspace.Lists.Select(l => l.Title));
        await workspace.SelectFolderAsync(null);

        // keep: lists move to the parent; delete: the folder's lists go to Deleted.
        Assert.True(await workspace.DeleteFolderAsync(workspace.FindFolder(projects.Id)!, keepContents: true));
        Assert.Equal(archive.Id, (await app.Lists().GetListAsync(a.Id)).FolderId);
        Assert.Contains("contents=keep", app.Requests("DELETE", "/v1/list-folders/").Last().Query);
        app.Dialogs.Answer(true);
        Assert.True(await workspace.DeleteFolderAsync(workspace.FindFolder(work.Id)!, keepContents: false));
        Assert.Contains("contents=delete", app.Requests("DELETE", "/v1/list-folders/").Last().Query);
        await workspace.SetFilterAsync(ListFilter.Deleted);
        Assert.Equal(["B"], workspace.Lists.Select(l => l.Title));
        Assert.True(await workspace.RestoreListAsync(workspace.Lists.Single()));
        await workspace.SetFilterAsync(ListFilter.My);
        Assert.Equal(["A", "B"], workspace.Lists.Select(l => l.Title).Order());

        // Share and watch a folder.
        await workspace.ShareFolderAsync(workspace.FindFolder(archive.Id)!);
        Assert.Equal(new ShareTarget("list-folders", archive.Id, "Archive"), app.ShareDialog.Opened.Single());
        Assert.True(await workspace.ToggleWatchFolderAsync(workspace.FindFolder(archive.Id)!));
        Assert.True(workspace.FindFolder(archive.Id)!.Watching);
    }

    [Fact]
    public async Task More_list_actions_duplicate_save_as_template_and_transfer()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var list = await app.CreateListAsync("Roadmap", rows: Enumerable.Range(1, 12).Select(i => (object)new { name = $"Item {i}" }));
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        var copy = await detail.DuplicateAsync("Roadmap copy", includeRows: true);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        Assert.Equal(copy!.Id, app.Navigation.CurrentParameter);
        Assert.Equal(12, copy.RowCount);
        Assert.Equal(list.Id, copy.CreatedFrom!["duplicate_of"].GetString());

        var template = await detail.SaveAsTemplateAsync("Roadmap template", includeRows: true);
        Assert.Equal(10, template!.SampleRows.Count); // up to 10 sample rows
        Assert.Contains((await app.Lists().GetTemplatesAsync()).Data, t => t.Id == template.Id && t.Scope == "mine");

        app.Dialogs.Answer(true);
        Assert.True(await detail.TransferAsync("@grace"));
        Assert.Equal("manager", detail.MyRole); // the previous owner keeps manager
        Assert.False(detail.IsOwner);
        Assert.True(detail.CanManage);
        Assert.Equal(app.Server.Grace.Id, detail.List!.OwnerId);
        Assert.False(await detail.DeleteListAsync());
        Assert.False(await detail.TransferAsync(""));
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Settings_connections_child_lists_breadcrumbs_and_the_entity_diagram()
    {
        await using var app = await ListsKit.StartAsync(plan: "standard", realtime: false);
        var people = await app.CreateListAsync("People");
        var projects = await app.CreateListAsync("Projects");
        var detail = await app.OpenAsync(projects.Id, waitForRealtime: false);

        var settings = (await detail.OpenSettingsAsync())!;
        settings.Title = "All projects";
        settings.Description = "Everything we're doing";
        settings.Visibility = "public";
        Assert.Contains(settings.Parents, p => p.Id == people.Id);
        settings.ParentListId = people.Id;
        Assert.True(await detail.SaveSettingsAsync());
        var patch = app.Requests("PATCH", $"/v1/lists/{projects.Id}").Single();
        Assert.DoesNotContain("collaborative", patch.Body);
        Assert.DoesNotContain("searchable_rows", patch.Body);
        Assert.Equal("All projects", detail.Title);
        Assert.Equal(["People"], detail.Breadcrumbs.Select(b => b.Title));
        Assert.True(detail.IsPublic);
        Assert.Contains("/@ada/lists/", detail.PublicUrl);
        Assert.EndsWith($"/v1/lists/{projects.Id}/rss", detail.RssUrl);

        var child = await detail.AddChildListAsync("Q1 projects");
        Assert.Equal(projects.Id, child!.ParentListId);
        Assert.Contains(detail.ChildLists, c => c.Id == child.Id);

        Assert.True(await detail.ConnectAsync(people.Id, "staffed by"));
        var connection = Assert.Single(detail.Connections);
        Assert.Equal("staffed by", connection.Label);
        Assert.Equal(projects.Id, connection.FromListId);

        // The workspace's Tree and Entity diagram overviews.
        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        Assert.True(await workspace.SetOverviewAsync(ListsOverview.Tree));
        var root = Assert.Single(workspace.TreeRoots);
        Assert.Equal("People", root.Title);
        Assert.Equal("Q1 projects", root.Children.Single().Children.Single().Title);
        Assert.True(await workspace.SetOverviewAsync(ListsOverview.Erd));
        Assert.Equal(3, workspace.ErdNodes.Count);
        Assert.Contains(workspace.ErdEdges, e => e.Kind == "connection" && e.Label == "staffed by");
        Assert.Equal(2, workspace.ErdEdges.Count(e => e.Kind == "parent"));
        Assert.True(workspace.ErdNodes.Single(n => n.Title == "Q1 projects").X > workspace.ErdNodes.Single(n => n.Title == "People").X);
        Assert.True(workspace.ErdWidth > 0);

        Assert.True(await detail.DisconnectAsync(connection));
        Assert.Empty((await app.Lists().GetConnectionsAsync(projects.Id)).Data);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Export_saves_inline_or_tracks_a_job_with_a_toast()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var list = await app.CreateListAsync("Shopping", rows: [new { name = "Milk", points = 2 }, new { name = "Bread, rye" }]);
        var detail = await app.OpenAsync(list.Id, waitForRealtime: false);

        Assert.True(await detail.ExportAsync("csv"));
        var csv = Encoding.UTF8.GetString(app.Files.Saved["Shopping.csv"]);
        Assert.StartsWith("Name,Status,Email,Due,Points,Done", csv);
        Assert.Contains("\"Bread, rye\"", csv);
        Assert.True(await detail.ExportAsync("md"));
        Assert.Contains("| Milk |", Encoding.UTF8.GetString(app.Files.Saved["Shopping.md"]));

        app.Store().InlineExportLimit = 1;
        Assert.True(await detail.ExportAsync("json"));
        Assert.Equal("Your export is ready.", detail.StatusMessage);
        Assert.NotNull(detail.ExportDownloadUrl);
        var toast = Assert.Single(app.Notifier.Toasts);
        Assert.Equal("Export ready", toast.Title);
        await detail.OpenExportDownloadCommand.ExecuteAsync(null);
        Assert.Single(app.Launcher.Opened);
        await detail.CloseAsync();
    }

    [Fact]
    public async Task Delete_restore_watch_share_and_the_list_filters()
    {
        await using var app = await ListsKit.StartAsync(realtime: false);
        var mine = await app.CreateListAsync("Mine");
        app.Server.Grace.Plan = "standard";
        await using var grace = await app.SignInOtherAsync(app.Server.Grace);
        var theirs = await grace.Lists.CreateListAsync(new Api.Clients.ListCreateRequest { Title = "Grace's" });
        var publicList = await grace.Lists.CreateListAsync(new Api.Clients.ListCreateRequest { Title = "Public notes", Visibility = "public" });
        app.Store().Grant(theirs.Id, app.Server.Ada.Id, "viewer");

        var workspace = app.Get<ListsWorkspaceViewModel>();
        await workspace.OnNavigatedToAsync(null);
        Assert.Equal(["Mine"], workspace.Lists.Select(l => l.Title));
        await workspace.SetFilterAsync(ListFilter.Shared);
        Assert.Equal(["Grace's"], workspace.Lists.Select(l => l.Title));
        await workspace.SetFilterAsync(ListFilter.All);
        Assert.Equal(2, workspace.Lists.Count);

        // Watch a public list I have no role on; it shows under Watching with no role.
        var detail = await app.OpenAsync(publicList.Id, waitForRealtime: false);
        Assert.False(detail.CanEdit);
        Assert.True(await detail.ToggleWatchAsync());
        Assert.True(detail.Watching);
        await workspace.SetFilterAsync(ListFilter.Watching);
        var watched = Assert.Single(workspace.Lists);
        Assert.Null(watched.MyRole);
        Assert.True(await detail.ToggleWatchAsync());
        Assert.False(detail.Watching);
        await detail.CloseAsync();

        // Share opens the shared dialog.
        var own = await app.OpenAsync(mine.Id, waitForRealtime: false);
        await own.ShareAsync();
        Assert.Equal(new ShareTarget("lists", mine.Id, "Mine"), app.ShareDialog.Opened.Single());

        // Delete (soft) and restore from Deleted.
        app.Dialogs.Answer(true);
        Assert.True(await own.DeleteListAsync());
        Assert.Equal(Pages.Lists, app.Navigation.Current);
        await workspace.SetFilterAsync(ListFilter.Deleted);
        Assert.Equal(["Mine"], workspace.Lists.Select(l => l.Title));
        Assert.NotNull(workspace.Lists[0].DeletedAt);
        workspace.OpenList(workspace.Lists[0]);
        Assert.Equal(Pages.Lists, app.Navigation.Current); // deleted lists don't open
        Assert.True(await workspace.RestoreListAsync(workspace.Lists[0]));
        await workspace.SetFilterAsync(ListFilter.My);
        Assert.Equal(["Mine"], workspace.Lists.Select(l => l.Title));
        workspace.OpenList(workspace.Lists[0]);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
    }
}
