using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Documents;

namespace InterlinedList.E2E.Documents;

/// <summary>Markdown mode: no realtime, or a schema this build doesn't know (spec §7.3, gaps G38).</summary>
public sealed class DocumentEditorMarkdownTests
{
    [Fact]
    public async Task Without_realtime_editors_get_markdown_mode_and_save_with_if_match()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Ada, "Notes", "First line");
        var (editor, bridge) = await app.OpenEditorAsync(doc.Id);

        Assert.Equal(EditorMode.Markdown, editor.Mode);
        Assert.Null(bridge.Loaded); // the live editor isn't used
        Assert.Contains("connection", editor.ModeNotice);
        Assert.Equal("First line", editor.MarkdownText);
        Assert.Equal(1, editor.Version);

        editor.MarkdownText = "First line\n\nSecond line";
        Assert.True(editor.IsDirty);
        Assert.Equal(SaveStatus.NotSaved, editor.SaveStatus);
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(SaveStatus.Saved, editor.SaveStatus);
        Assert.False(editor.IsDirty);
        var put = Assert.Single(app.State.RequestsTo("PUT", $"/v1/documents/{doc.Id}/content"));
        Assert.Equal("W/\"1\"", put.Headers["If-Match"]);
        Assert.Equal(2, editor.Version);
        Assert.Equal("First line\n\nSecond line", doc.Markdown);
        // It re-read the document right before writing (live edits don't change the version).
        Assert.Equal(2, app.Count("GET", $"/v1/documents/{doc.Id}"));
        // Never through /updates.
        Assert.Empty(app.State.RequestsTo("POST", $"/v1/documents/{doc.Id}/updates"));
    }

    [Fact]
    public async Task Changes_made_by_others_are_merged_before_writing()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Ada, "Notes", "One\n\nTwo\n\nThree", grants: (app.Server.Grace, "editor"));
        var (editor, _) = await app.OpenEditorAsync(doc.Id);

        // Grace changes the last paragraph (live edits leave the version alone, so If-Match can't see it).
        doc.Markdown = "One\n\nTwo\n\nThree (Grace)";
        editor.MarkdownText = "One (Ada)\n\nTwo\n\nThree";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(SaveStatus.Saved, editor.SaveStatus);
        Assert.Equal("One (Ada)\n\nTwo\n\nThree (Grace)", doc.Markdown);
        Assert.Equal(doc.Markdown, editor.MarkdownText);
        Assert.Equal("Merged with changes someone else made.", editor.StatusMessage);
    }

    [Fact]
    public async Task Conflicting_changes_ask_which_version_to_keep()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Ada, "Notes", "Shared line", grants: (app.Server.Grace, "editor"));
        var (editor, _) = await app.OpenEditorAsync(doc.Id);

        await app.PutContentAsAsync(app.Server.Grace, doc.Id, "Grace's line");
        editor.MarkdownText = "Ada's line";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.True(editor.HasConflict);
        Assert.Equal("Grace's line", editor.TheirsMarkdown);
        Assert.Equal(SaveStatus.NotSaved, editor.SaveStatus);
        Assert.DoesNotContain(app.State.RequestsTo("PUT", $"/v1/documents/{doc.Id}/content"), r => r.UserId == app.Server.Ada.Id);

        await editor.KeepMineCommand.ExecuteAsync(null);
        Assert.False(editor.HasConflict);
        Assert.Equal("Ada's line", doc.Markdown);
        var put = app.State.RequestsTo("PUT", $"/v1/documents/{doc.Id}/content").Last();
        Assert.Equal($"W/\"{doc.Version - 1}\"", put.Headers["If-Match"]);

        // And the other way round.
        await app.PutContentAsAsync(app.Server.Grace, doc.Id, "Grace again");
        editor.MarkdownText = "Ada again";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(editor.HasConflict);
        await editor.UseTheirsCommand.ExecuteAsync(null);
        Assert.Equal("Grace again", editor.MarkdownText);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task A_stale_version_is_retried_after_rereading()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var doc = app.Seed(app.Server.Ada, "Notes", "A\n\nB");
        var (editor, _) = await app.OpenEditorAsync(doc.Id);

        // The first write races another writer and gets 409 version_conflict.
        var raced = false;
        app.Docs().BeforeContentWrite = d =>
        {
            if (raced) return;
            raced = true;
            d.Version++; // someone wrote between our read and our write
        };
        editor.MarkdownText = "A\n\nB\n\nC";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.Equal(SaveStatus.Saved, editor.SaveStatus);
        Assert.Equal(2, app.Count("PUT", $"/v1/documents/{doc.Id}/content"));
        Assert.Equal("A\n\nB\n\nC", doc.Markdown);
    }

    [Fact]
    public async Task A_schema_mismatch_opens_markdown_for_editors_and_read_only_for_viewers()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        app.Docs().SchemaVersion = "ffffffffffffffff"; // the API moved on; this build doesn't know it
        var mine = app.Seed(app.Server.Ada, "Mine", "Text");
        var (editor, bridge) = await app.OpenEditorAsync(mine.Id);

        Assert.Equal(EditorMode.Markdown, editor.Mode);
        Assert.Null(bridge.Loaded);
        Assert.Contains(app.Dialogs.Shown, s => s.StartsWith("Editing as Markdown") && s.Contains("Only src, alt and title are kept."));

        var theirs = app.Seed(app.Server.Grace, "Theirs", "# Title\n\nBody", grants: (app.Server.Ada, "viewer"));
        var (viewer, _) = await app.OpenEditorAsync(theirs.Id);
        Assert.Equal(EditorMode.ReadOnly, viewer.Mode);
        Assert.Contains("<h1", viewer.ReadOnlyHtml);
        Assert.Contains("read-only", viewer.ModeNotice);
    }

    [Fact]
    public async Task Markdown_mode_warns_when_others_are_in_the_document()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        app.Docs().SchemaVersion = "ffffffffffffffff";
        var doc = app.Seed(app.Server.Ada, "Mine", "Text", grants: (app.Server.Grace, "editor"));
        var (editor, _) = await app.OpenEditorAsync(doc.Id, waitForChannel: false);
        await TestApp.Eventually(() => app.Session.Realtime!.GrantedChannels.Contains($"doc/{doc.Id}"));
        await Task.Delay(150);

        // Grace's web editor announces itself.
        var state = System.Text.Encoding.UTF8.GetBytes("{\"user\":{\"name\":\"Grace Hopper\"}}");
        var update = new List<byte> { 1, 0x89, 0x06, 1, (byte)state.Length };
        update.AddRange(state);
        app.Server.Realtime.Publish($"doc/{doc.Id}/awareness", "awareness", new { update = Convert.ToBase64String(update.ToArray()), client = 777 });
        await TestApp.Eventually(() => editor.OthersEditing);
        Assert.Equal("Grace Hopper has this document open.", editor.OthersText);

        // And a live edit by someone else is flagged (the next save merges it).
        app.Server.Realtime.Publish($"doc/{doc.Id}", "doc.update", new { update = "AA==", watermark = "99", prev_watermark = "98", actor = app.Server.Grace.Id });
        await TestApp.Eventually(() => editor.RemoteChanged);
    }
}
