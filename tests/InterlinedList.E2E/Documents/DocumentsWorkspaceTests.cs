using InterlinedList.Api.Clients;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Documents;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Documents;

public sealed class DocumentsWorkspaceTests
{
    private static async Task<(TestApp App, DocumentsWorkspaceViewModel Workspace)> StartAsync()
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var ws = app.Get<DocumentsWorkspaceViewModel>();
        ws.SearchDelay = TimeSpan.Zero;
        await ws.OnNavigatedToAsync(null);
        return (app, ws);
    }

    [Fact]
    public async Task New_blank_document_is_created_in_the_chosen_folder_and_opened()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await app.Client().CreateFolderAsync("Work");
        await ws.RefreshAsync();
        Assert.Equal("0 of 5 documents", ws.UsageText);

        await ws.NewDocumentCommand.ExecuteAsync(null);
        var dialog = Assert.IsType<NewDocumentViewModel>(ws.NewDocument);
        Assert.Equal(["Top level", "Work"], dialog.Folders.Select(f => f.Path));
        Assert.Equal("Blank", dialog.StartFrom?.Title);
        dialog.Title = "Plan";
        dialog.Folder = dialog.Folders.Single(f => f.Path == "Work");
        dialog.Visibility = dialog.Visibilities.Single(v => v.Value == DocumentVisibility.Link);
        await dialog.CreateCommand.ExecuteAsync(null);

        Assert.Null(dialog.ErrorMessage);
        var doc = Assert.Single(app.Docs().Docs.Values);
        Assert.Equal("Plan", doc.Title);
        Assert.Equal("link", doc.Visibility);
        Assert.Equal(ws.RootFolders.Single().Id, doc.FolderId);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);
        Assert.Equal(doc.Id, app.Navigation.CurrentParameter);
        var post = Assert.Single(app.State.RequestsTo("POST", "/v1/documents"));
        Assert.False(string.IsNullOrEmpty(post.Headers["Idempotency-Key"]));
        await TestApp.Eventually(() => app.Session.Plan?.Usage.Documents == 1);
    }

    [Fact]
    public async Task New_document_from_a_default_template()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await ws.AddDefaultTemplatesCommand.ExecuteAsync(null);
        Assert.Contains("Added 5 templates", ws.StatusMessage);
        // Templates live in _templates and don't count against the Free plan.
        Assert.Contains(ws.RootFolders, f => f.IsTemplates);
        Assert.Equal(0, app.Docs().OwnedCount(app.Server.Ada.Id));

        await ws.NewDocumentCommand.ExecuteAsync(null);
        var dialog = ws.NewDocument!;
        Assert.Contains(dialog.Templates, t => t.Title == "Meeting Notes");
        dialog.Title = "Standup 12 Dec";
        dialog.StartFrom = dialog.Templates.Single(t => t.Title == "Meeting Notes");
        await dialog.CreateCommand.ExecuteAsync(null);

        Assert.Single(app.State.RequestsTo("POST", "/v1/documents/from-template"));
        var created = app.Docs().FindByTitle("Standup 12 Dec")!;
        Assert.Contains("Meeting Notes", created.Markdown);
        Assert.False(created.IsTemplate);

        // Seeding again adds nothing.
        await ws.AddDefaultTemplatesCommand.ExecuteAsync(null);
        Assert.Equal("You already have the default templates.", ws.StatusMessage);
    }

    [Fact]
    public async Task Rename_move_and_change_visibility()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        var folder = await app.Client().CreateFolderAsync("Archive");
        await app.Client().CreateAsync("Draft");
        await ws.RefreshAsync();
        var item = Assert.Single(ws.Documents);

        app.Dialogs.Answer("Final");
        await ws.RenameDocumentCommand.ExecuteAsync(item);
        Assert.Equal("Final", item.Title);

        Assert.True(await ws.MoveDocumentAsync(item, folder.Id));
        Assert.Equal(folder.Id, app.Docs().FindByTitle("Final")!.FolderId);
        Assert.Equal(1, ws.FindFolder(folder.Id)!.DocumentCount);

        Assert.True(await ws.SetVisibilityAsync(item, DocumentVisibility.Public));
        Assert.Equal("Public", item.VisibilityLabel);
        Assert.Equal("public", app.Docs().FindByTitle("Final")!.Visibility);

        // Back to the top level: folder_id is sent as an explicit null.
        Assert.True(await ws.MoveDocumentAsync(item, null));
        Assert.Contains("\"folder_id\":null", app.State.RequestsTo("PATCH", "/v1/documents/").Last().Body);
        Assert.Null(app.Docs().FindByTitle("Final")!.FolderId);
    }

    [Fact]
    public async Task Folders_can_be_nested_renamed_moved_and_deleted()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        app.Dialogs.Answer("Projects");
        await ws.NewFolderCommand.ExecuteAsync(null);
        var projects = Assert.Single(ws.RootFolders);

        app.Dialogs.Answer("Website");
        await ws.NewFolderCommand.ExecuteAsync(projects);
        var website = Assert.Single(ws.FindFolder(projects.Id)!.Children);
        Assert.Equal(["Projects", "Projects / Website"], ws.FolderOptions().Select(o => o.Path));

        app.Dialogs.Answer(new string('x', 81));
        await ws.NewFolderCommand.ExecuteAsync(null);
        Assert.Contains("80 characters", ws.ErrorMessage);

        app.Dialogs.Answer("Site");
        await ws.RenameFolderCommand.ExecuteAsync(website);
        Assert.Equal("Site", ws.FindFolder(website.Id)!.Name);

        // A folder can't go inside its own subfolder.
        Assert.False(await ws.MoveFolderAsync(ws.FindFolder(projects.Id)!, website.Id));
        Assert.Contains("can't move into itself", ws.ErrorMessage);

        Assert.True(await ws.MoveFolderAsync(ws.FindFolder(website.Id)!, null));
        Assert.Equal(2, ws.RootFolders.Count);

        // Deleting moves its documents to the parent (here, the top level).
        var doc = await app.Client().CreateAsync("Inside", website.Id);
        await ws.RefreshAsync();
        app.Dialogs.Answer(true);
        await ws.DeleteFolderCommand.ExecuteAsync(ws.FindFolder(website.Id));
        Assert.Contains(app.Dialogs.Shown, s => s.Contains("move to the top level"));
        Assert.Null(ws.FindFolder(website.Id));
        Assert.Null(app.Docs().Find(doc.Id)!.FolderId);
    }

    [Fact]
    public async Task Folder_export_follows_the_job_and_share_opens_the_dialog()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await app.Client().CreateFolderAsync("Recipes");
        await ws.RefreshAsync();
        var folder = Assert.Single(ws.RootFolders);

        await ws.ExportFolderCommand.ExecuteAsync(folder);
        Assert.Null(ws.ErrorMessage);
        Assert.Single(app.State.RequestsTo("POST", $"/v1/doc-folders/{folder.Id}/export"));
        var download = Assert.Single(app.Launcher.Opened);
        Assert.Contains("/fake-download/", download.ToString());
        Assert.Contains("ready", ws.StatusMessage);

        await ws.ShareFolderCommand.ExecuteAsync(folder);
        Assert.Equal(new ShareTarget("doc-folders", folder.Id, "Recipes"), Assert.Single(app.ShareDialog.Opened));
    }

    [Fact]
    public async Task Trash_and_restore()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await app.Client().CreateAsync("Old notes");
        await ws.RefreshAsync();
        var item = Assert.Single(ws.Documents);

        app.Dialogs.Answer(true);
        await ws.DeleteDocumentCommand.ExecuteAsync(item);
        Assert.Empty(ws.Documents);
        Assert.NotNull(app.Docs().FindByTitle("Old notes")!.DeletedAt);

        ws.SelectedTab = ws.Tabs.Single(t => t.Scope == DocumentScopes.Trash);
        await TestApp.Eventually(() => ws.Documents.Count == 1 && !ws.IsBusy);
        var trashed = ws.Documents.Single();
        Assert.True(trashed.InTrash);
        await ws.RestoreDocumentCommand.ExecuteAsync(trashed);
        Assert.Empty(ws.Documents);
        Assert.Null(app.Docs().FindByTitle("Old notes")!.DeletedAt);
        Assert.Equal("Restored “Old notes”.", ws.StatusMessage);
    }

    [Fact]
    public async Task Free_plan_limit_is_shown_and_enforced_before_starting()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        for (var i = 1; i <= 5; i++) await app.Client().CreateAsync($"Doc {i}");
        await app.Session.RefreshCapabilitiesAsync();
        await ws.RefreshAsync();

        Assert.Equal("5 of 5 documents", ws.UsageText);
        Assert.False(ws.CanCreate);
        Assert.Contains("5 of 5 documents used", ws.CreateDisabledReason);
        await ws.NewDocumentCommand.ExecuteAsync(null);
        Assert.Null(ws.NewDocument);
        Assert.Equal(ws.CreateDisabledReason, ws.ErrorMessage);

        // The server agrees, if anything tries anyway.
        var e = await Assert.ThrowsAsync<InterlinedList.Core.Errors.ApiException>(() => app.Client().CreateAsync("Sixth"));
        Assert.Equal("limit_reached", e.Code);

        // Restoring from Trash counts too: the app checks first.
        app.Dialogs.Answer(true);
        await ws.DeleteDocumentCommand.ExecuteAsync(ws.Documents.First());
        await app.Session.RefreshCapabilitiesAsync();
        await app.Client().CreateAsync("Replacement");
        await app.Session.RefreshCapabilitiesAsync();
        ws.SelectedTab = ws.Tabs.Single(t => t.Scope == DocumentScopes.Trash);
        await TestApp.Eventually(() => ws.Documents.Count == 1 && !ws.IsBusy);
        await ws.RestoreDocumentCommand.ExecuteAsync(ws.Documents.Single());
        Assert.Contains("5 of 5", ws.ErrorMessage);
        Assert.DoesNotContain(app.State.RequestsTo("POST", "/v1/documents/"), r => r.Path.EndsWith("/restore"));
    }

    [Fact]
    public async Task Tabs_and_search()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await app.Client().CreateAsync("Garden plan", markdown: "Tomatoes and basil");
        await app.Client().CreateAsync("Budget");
        app.Seed(app.Server.Grace, "Grace's roadmap", "Ships in spring", grants: (app.Server.Ada, "editor"));
        await ws.RefreshAsync();
        Assert.Equal(2, ws.Documents.Count);

        ws.SearchText = "basil"; // content search
        await TestApp.Eventually(() => ws.Documents.Count == 1 && ws.Documents[0].Title == "Garden plan");
        Assert.Contains(app.State.RequestsTo("GET", "/v1/documents"), r => r.Query.Contains("q=basil"));

        ws.SearchText = "";
        ws.SelectedTab = ws.Tabs.Single(t => t.Scope == DocumentScopes.Shared);
        await TestApp.Eventually(() => ws.Documents.Count == 1 && !ws.IsBusy);
        var shared = ws.Documents.Single();
        Assert.Equal("Grace's roadmap", shared.Title);
        Assert.True(shared.IsShared);
        Assert.Equal("Shared by @grace", shared.SharedLabel);
        Assert.Equal("editor", shared.Role);

        ws.SelectedTab = ws.Tabs.Single(t => t.Scope == DocumentScopes.All);
        await TestApp.Eventually(() => ws.Documents.Count == 3 && !ws.IsBusy);
    }

    [Fact]
    public async Task Share_create_from_and_open_from_the_list()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        var doc = await app.Client().CreateAsync("Trip");
        await ws.RefreshAsync();
        var item = ws.Documents.Single();

        await ws.ShareDocumentCommand.ExecuteAsync(item);
        Assert.Equal(new ShareTarget("documents", doc.Id, "Trip"), Assert.Single(app.ShareDialog.Opened));

        ws.CreateFromCommand.Execute(item);
        Assert.Equal(Pages.CreateFrom, app.Navigation.Current);
        var source = Assert.IsType<CreateFromSource>(app.Navigation.CurrentParameter);
        Assert.Equal("document", source.Type);
        Assert.Equal([doc.Id], source.Ids);

        ws.OpenCommand.Execute(item);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);
        Assert.Equal(doc.Id, app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Export_markdown_html_and_pdf()
    {
        var (app, ws) = await StartAsync();
        await using var _ = app;
        await app.Client().CreateAsync("Notes", markdown: "# Notes\n\nHello");
        await ws.RefreshAsync();
        var item = ws.Documents.Single();

        Assert.True(await ws.ExportDocumentAsync(item, ExportFormats.Markdown));
        Assert.Equal("# Notes\n\nHello", System.Text.Encoding.UTF8.GetString(app.Files.Saved["notes.md"]));
        Assert.True(await ws.ExportDocumentAsync(item, ExportFormats.Html));
        Assert.Contains("<h1>Notes</h1>", System.Text.Encoding.UTF8.GetString(app.Files.Saved["notes.html"]));

        Assert.True(await ws.ExportDocumentAsync(item, ExportFormats.Pdf));
        Assert.Contains(app.State.RequestsTo("GET", $"/v1/documents/{item.Id}/export"), r => r.Query.Contains("format=pdf"));
        Assert.Contains("/fake-download/", Assert.Single(app.Launcher.Opened).ToString());
        Assert.Contains("PDF", ws.StatusMessage);
    }
}
