using System.Text.Json;
using InterlinedList.Core.Models;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Documents;

namespace InterlinedList.E2E.Documents;

/// <summary>Comments, versions and blog publishing.</summary>
public sealed class DocumentPanesTests
{
    [Fact]
    public async Task Comments_anchor_a_quote_and_resolve_and_reopen()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Ada, "Notes", "The quick brown fox");
        var (editor, _) = await app.OpenEditorAsync(doc.Id);
        var comments = editor.Comments;
        await TestApp.Eventually(() => !comments.IsBusy);

        await editor.CommentOnSelectionCommand.ExecuteAsync("quick brown");
        Assert.Equal("quick brown", comments.DraftQuote);
        comments.Draft = "Is it really quick?";
        await comments.AddCommand.ExecuteAsync(null);
        var thread = Assert.Single(comments.Threads);
        Assert.Equal("quick brown", thread.Quote);
        Assert.True(thread.IsMine);
        var post = Assert.Single(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/comments"));
        Assert.Contains("\"anchor\":{\"quote\":\"quick brown\"}", post.Body);

        // Replies carry no anchor.
        thread.ReplyDraft = "Yes.";
        await comments.ReplyCommand.ExecuteAsync(thread);
        Assert.Single(thread.Replies);
        var reply = app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/comments").Last();
        Assert.DoesNotContain("anchor", reply.Body);
        Assert.Contains($"\"parent_id\":\"{thread.Id}\"", reply.Body);

        // Edit own.
        comments.BeginEditCommand.Execute(thread);
        thread.EditDraft = "Is it quick?";
        await comments.SaveEditCommand.ExecuteAsync(thread);
        Assert.Equal("Is it quick?", thread.Body);

        // The quote is a snapshot: "not found" is normal after the text changes.
        comments.MarkQuotes("The slow fox");
        Assert.False(thread.QuoteFound);

        await comments.ResolveCommand.ExecuteAsync(thread);
        Assert.Empty(comments.Threads);
        comments.ShowResolved = true;
        await TestApp.Eventually(() => comments.Threads.Count == 1 && !comments.IsBusy);
        Assert.True(comments.Threads[0].IsResolved);
        Assert.Contains(app.State.RequestsTo("GET", $"/v1/documents/{doc.Id}/comments"), r => r.Query.Contains("include_resolved=true"));

        await comments.ReopenCommand.ExecuteAsync(comments.Threads[0]);
        Assert.False(comments.Threads[0].IsResolved);
        Assert.Contains("\"resolved\":false", app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/comments/{thread.Id}/resolve").Last().Body);

        app.Dialogs.Answer(true);
        await comments.DeleteCommand.ExecuteAsync(comments.Threads[0]);
        Assert.Empty(comments.Threads);
        Assert.Empty(doc.Comments);
    }

    [Fact]
    public async Task Versions_save_view_with_diff_and_restore()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var doc = app.Seed(app.Server.Ada, "Plan", "Version one");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);
        var versions = editor.Versions;
        // Opening the editor loads the pane in the background; finish that load first so it
        // can't replace the list while the test reads it.
        await versions.RefreshAsync();
        // Realtime refreshes (doc.version_created) update the list on the socket thread in
        // tests, so read stable snapshots of it.
        List<VersionItemViewModel> Items()
        {
            while (true)
            {
                try { return versions.Versions.ToList(); }
                catch (InvalidOperationException) { }
            }
        }

        versions.NewVersionName = "First draft";
        await versions.SaveCommand.ExecuteAsync(null);
        // Automatic snapshots may also appear; the named version is the one we saved.
        await TestApp.Eventually(() => Items().Any(v => v.Label == "First draft"), what: "the saved version");
        var named = Items().Single(v => v.Label == "First draft");
        Assert.Equal("First draft", named.Label);
        Assert.True(named.IsNamed);

        bridge.Type(" and two");
        await TestApp.Eventually(() => doc.Markdown == "Version one and two\n");

        // A version created elsewhere refreshes the pane (doc.version_created).
        await app.Client().SaveVersionAsync(doc.Id, "Checkpoint");
        await TestApp.Eventually(() => Items().Any(v => v.Label == "Checkpoint"), TimeSpan.FromSeconds(5), "doc.version_created");

        // View with a diff against the current content (asked from the editor).
        _ = Task.Run(async () =>
        {
            await TestApp.Eventually(() => bridge.Of<EditorGetMarkdown>().Count > 0);
            bridge.Raise(EditorMessage.Markdown("Version one and two\n"));
        });
        versions.ShowDiff = true;
        await versions.ViewCommand.ExecuteAsync(Items().Single(v => v.Label == "First draft"));
        Assert.Equal("Version one", versions.ViewingMarkdown);
        await TestApp.Eventually(() => versions.Diff.Count > 0);
        Assert.Contains(versions.Diff, l => l.Kind == DiffKind.Removed && l.Text == "Version one");
        Assert.Contains(versions.Diff, l => l.Kind == DiffKind.Added && l.Text == "Version one and two");

        app.Dialogs.Answer(true);
        var fetchesBefore = editor.StateFetches;
        await versions.RestoreCommand.ExecuteAsync(Items().Single(v => v.Label == "First draft"));
        Assert.Contains(app.Dialogs.Shown, s => s.Contains("“Before restore”"));
        Assert.Contains("Before restore", versions.StatusMessage);
        Assert.Equal("Version one", doc.Markdown);
        Assert.Contains(Items(), v => v.Label == "Before restore");
        // The editor picks up the restored content.
        await TestApp.Eventually(() => editor.StateFetches > fetchesBefore);
        await TestApp.Eventually(() => bridge.Text == "Version one", TimeSpan.FromSeconds(5), "restored text in the editor");
    }

    [Fact]
    public async Task Publishing_omits_the_announcement_unless_ticked()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = await app.Client().CreateAsync("My First Post!", markdown: "Hello blog");
        var publish = app.Get<PublishDialogViewModel>();
        await publish.LoadAsync(doc.Id);

        Assert.Equal("my-first-post", publish.Slug);
        Assert.Equal("Publish", publish.PrimaryButtonText);
        Assert.Contains("makes this document public", publish.Warning);
        Assert.False(publish.HasTargets);

        publish.Slug = "Bad Slug";
        await publish.PublishCommand.ExecuteAsync(null);
        Assert.NotNull(publish.SlugError);
        Assert.Empty(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/publish"));

        publish.Slug = "first-post";
        publish.Excerpt = "Short";
        publish.TagsText = "intro, #hello, intro";
        await publish.PublishCommand.ExecuteAsync(null);
        Assert.Null(publish.ErrorMessage);
        var request = Assert.Single(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/publish"));
        using (var body = JsonDocument.Parse(request.Body!))
        {
            Assert.False(body.RootElement.TryGetProperty("announce", out _));
            Assert.Equal(["intro", "hello"], body.RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
            Assert.False(body.RootElement.TryGetProperty("publish_at", out _));
        }
        var stored = app.Docs().Find(doc.Id)!;
        Assert.Equal("published", stored.Blog!.Status);
        Assert.Equal("public", stored.Visibility);
        Assert.False(stored.Blog.Announced);
    }

    [Fact]
    public async Task Announcement_with_text_and_cross_posting_and_a_schedule()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = await app.Client().CreateAsync("Launch", markdown: "We shipped");
        var publish = app.Get<PublishDialogViewModel>();
        await publish.LoadAsync(doc.Id);
        var now = DateTimeOffset.Now;
        publish.Now = () => now;

        publish.AddTarget(new AnnouncementTargetOption(new Integration
        {
            Id = "sa_01JABCDEFGHJKMNPQRSTVWXYZ0", Platform = "linkedin", Display = "Ada at LinkedIn", Health = "ok",
        }));
        publish.PublishDate = now.AddDays(1);
        publish.PublishTime = TimeSpan.FromHours(9);
        Assert.Equal("Schedule", publish.PrimaryButtonText);

        publish.Announce = true;
        publish.AnnounceText = "It's out!";
        publish.CrossPost = true;
        publish.Targets[0].IsSelected = true;
        Assert.True(publish.ShowsLinkedInOption);
        publish.LinkedInLinkAsFirstComment = true;
        await publish.PublishCommand.ExecuteAsync(null);
        Assert.Null(publish.ErrorMessage);

        var request = Assert.Single(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/publish"));
        using var body = JsonDocument.Parse(request.Body!);
        var announce = body.RootElement.GetProperty("announce");
        Assert.Equal("It's out!", announce.GetProperty("text").GetString());
        var syndication = announce.GetProperty("syndication");
        Assert.Equal("sa_01JABCDEFGHJKMNPQRSTVWXYZ0", syndication.GetProperty("targets")[0].GetProperty("account_id").GetString());
        Assert.True(syndication.GetProperty("linkedin_link_as_first_comment").GetBoolean());
        Assert.True(body.RootElement.TryGetProperty("publish_at", out _));
        Assert.Equal("scheduled", app.Docs().Find(doc.Id)!.Blog!.Status);
        Assert.Equal("Your post is scheduled.", publish.StatusMessage);

        // Ticked without text or targets: an empty announce object (the server uses the title).
        var second = await app.Client().CreateAsync("Second");
        var plain = app.Get<PublishDialogViewModel>();
        await plain.LoadAsync(second.Id);
        plain.Announce = true;
        await plain.PublishCommand.ExecuteAsync(null);
        var secondBody = app.State.RequestsTo("POST", $"/v1/documents/{second.Id}/publish").Single().Body!;
        Assert.Contains("\"announce\":{}", secondBody);
    }

    [Fact]
    public async Task A_published_document_updates_or_unpublishes_and_gets_a_hero_image()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = await app.Client().CreateAsync("Essay", markdown: "Words");
        await app.Client().PublishAsync(doc.Id, new InterlinedList.Api.Clients.PublishRequest { Slug = "essay" });

        var publish = app.Get<PublishDialogViewModel>();
        await publish.LoadAsync(doc.Id);
        Assert.True(publish.IsPublished);
        Assert.Equal("Update", publish.PrimaryButtonText);
        Assert.Equal("Blog post", publish.Title);
        Assert.Equal("essay", publish.Slug);

        publish.HeroAlt = "A sunrise";
        Assert.True(await publish.UploadHeroAsync(new InterlinedList.Presentation.Services.PickedFile("sun.jpg", "image/jpeg", 4, () => new MemoryStream([1, 2, 3, 4]))));
        Assert.NotNull(publish.HeroMediaId);
        Assert.Contains(app.State.RequestsTo("POST", "/v1/media/uploads"), r => r.Body!.Contains("\"purpose\":\"blog_hero\""));
        await publish.PublishCommand.ExecuteAsync(null);
        Assert.Null(publish.ErrorMessage);
        Assert.Equal(publish.HeroMediaId, app.Docs().Find(doc.Id)!.Blog!.HeroMediaId);
        Assert.Contains(app.State.RequestsTo("PATCH", $"/v1/media/{publish.HeroMediaId}"), r => r.Body!.Contains("A sunrise"));

        app.Dialogs.Answer(true);
        DocumentMeta? completed = new();
        publish.Completed += (_, m) => completed = m;
        await publish.UnpublishCommand.ExecuteAsync(null);
        Assert.Null(completed);
        Assert.Equal("draft", app.Docs().Find(doc.Id)!.Blog!.Status);
        Assert.Single(app.State.RequestsTo("DELETE", $"/v1/documents/{doc.Id}/publish"));
    }

    [Fact]
    public async Task Only_the_owner_can_publish()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Grace, "Grace's", "Text", grants: (app.Server.Ada, "manager"));
        var publish = app.Get<PublishDialogViewModel>();
        await publish.LoadAsync(doc.Id);
        Assert.Equal("Only the document's owner can publish it.", publish.ErrorMessage);
        Assert.Null(publish.Document);
    }
}
