using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Messages;

public sealed class MessageActionsTests
{
    [Fact]
    public async Task Dig_toggles_optimistically_and_takes_the_servers_count()
    {
        await using var app = await TestApp.StartAsync();
        var message = await app.PostAsAsync(app.Server.Grace, "Dig this");
        await app.SendAsAsync(app.Server.Mfa, HttpMethod.Put, $"/v1/messages/{message.Id}/dig");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();
        Assert.Equal(1, card.Digs);

        var dig = card.ToggleDigCommand.ExecuteAsync(null);
        Assert.True(card.IsDug);  // before the server answers
        Assert.Equal(2, card.Digs);
        await dig;
        Assert.True(card.IsDug);
        Assert.Equal(2, card.Digs);
        Assert.Contains((app.Server.Ada.Id, message.Id), app.Messages().Digs);

        await card.ToggleDigCommand.ExecuteAsync(null);
        Assert.False(card.IsDug);
        Assert.Equal(1, card.Digs);
        Assert.Single(app.State.RequestsTo("DELETE", $"/v1/messages/{message.Id}/dig"));
    }

    [Fact]
    public async Task A_failed_dig_rolls_back()
    {
        await using var app = await TestApp.StartAsync();
        var message = await app.PostAsAsync(app.Server.Grace, "Dig this");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();
        app.State.Faults.Enqueue(new FakeServer.InjectedFault("PUT", $"/v1/messages/{message.Id}/dig", 500, "internal", "Something broke."));

        await card.ToggleDigCommand.ExecuteAsync(null);

        Assert.False(card.IsDug);
        Assert.Equal(0, card.Digs);
        Assert.Equal("Something broke.", card.ErrorMessage);
    }

    [Fact]
    public async Task Push_and_unpush_a_public_message()
    {
        await using var app = await TestApp.StartAsync();
        var message = await app.PostAsAsync(app.Server.Grace, "Worth sharing");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();
        Assert.True(card.CanPush);

        await card.TogglePushCommand.ExecuteAsync(null);
        Assert.True(card.IsPushed);
        Assert.Equal(1, card.Pushes);
        Assert.Equal("Pushed.", card.StatusMessage);
        Assert.Single(app.Messages().Pushes);

        await card.TogglePushCommand.ExecuteAsync(null);
        Assert.False(card.IsPushed);
        Assert.Equal(0, card.Pushes);
        Assert.Empty(app.Messages().Pushes);
        Assert.Single(app.State.RequestsTo("DELETE", $"/v1/messages/{message.Id}/push"));
    }

    [Fact]
    public async Task Push_and_comment_posts_a_quote()
    {
        await using var app = await TestApp.StartAsync();
        var original = await app.PostAsAsync(app.Server.Grace, "Programs are poetry.");
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();

        timeline.Items[0].PushAndCommentCommand.Execute(null);
        var composer = await app.OpenComposerAsync((ComposeParameter)app.Navigation.CurrentParameter!);
        Assert.True(composer.IsQuote);
        Assert.StartsWith("Quoting @grace", composer.ContextText);

        var quote = await composer.PostAsync("And poetry is a program.");
        Assert.Equal("quote", quote.Kind);
        Assert.Equal(original.Id, quote.SubjectId);

        var card = timeline.Items[0];
        Assert.Equal(quote.Id, card.Id);
        Assert.True(card.HasQuoted);
        Assert.Equal("Programs are poetry.", card.Quoted!.Content);
        Assert.Equal("@grace", card.Quoted.HandleText);
    }

    [Fact]
    public async Task Bookmarks_page_lists_bookmarks_and_drops_removed_ones()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "Keep me");
        await app.PostAsAsync(app.Server.Grace, "Not me");
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();
        var keep = timeline.Items.Single(i => i.Content == "Keep me");

        await keep.ToggleBookmarkCommand.ExecuteAsync(null);
        Assert.True(keep.IsBookmarked);

        var bookmarks = app.Get<BookmarksViewModel>();
        await bookmarks.OnNavigatedToAsync(null);
        var saved = Assert.Single(bookmarks.Items);
        Assert.Equal("Keep me", saved.Content);
        Assert.True(saved.IsBookmarked);

        await saved.ToggleBookmarkCommand.ExecuteAsync(null);
        Assert.Empty(bookmarks.Items);
        Assert.True(bookmarks.IsEmpty);
        Assert.False(keep.IsBookmarked); // the timeline card agrees
        bookmarks.OnNavigatedFrom();
    }

    [Fact]
    public async Task Editing_sends_if_match_and_keeps_an_edit_history()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();
        await timeline.Composer.PostAsync("Frist post");
        var card = timeline.Items[0];

        var editor = await card.BeginEditAsync();
        Assert.NotNull(editor);
        Assert.Equal("W/\"1\"", editor.ETag);
        Assert.Equal("Frist post", editor.Content);
        editor.Content = "First post";
        editor.ContentWarning = "typos";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.True(editor.Saved);
        Assert.Null(editor.ErrorMessage);
        Assert.Equal("W/\"1\"", app.State.RequestsTo("PATCH", $"/v1/messages/{card.Id}").Single().Headers["If-Match"]);
        Assert.Equal("First post", card.Content);
        Assert.True(card.IsEdited);
        Assert.True(card.HasContentWarning);
        Assert.False(card.IsContentVisible);
        card.ToggleContentWarningCommand.Execute(null);
        Assert.True(card.IsContentVisible);

        await card.LoadEditHistoryCommand.ExecuteAsync(null);
        Assert.Equal(["First post", "Frist post"], card.EditHistory.Select(e => e.Content));
        Assert.True(card.EditHistory[0].IsCurrent);
    }

    [Fact]
    public async Task An_edit_conflict_explains_and_reload_shows_the_newer_version()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();
        var posted = await timeline.Composer.PostAsync("Version one");
        var editor = (await timeline.Items[0].BeginEditAsync())!;

        // Edited on another device in the meantime.
        await app.SendAsAsync(app.Server.Ada, HttpMethod.Patch, $"/v1/messages/{posted.Id}", new { content = "Version two (other PC)" }, ifMatch: "W/\"1\"");

        editor.Content = "Version two (this PC)";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.False(editor.Saved);
        Assert.True(editor.HasConflict);
        Assert.Equal("Someone else changed this while you were editing. Reload to see their changes.", editor.ErrorMessage);
        Assert.Equal("Version one", timeline.Items[0].Content);

        await editor.ReloadCommand.ExecuteAsync(null);
        Assert.Equal("Version two (other PC)", editor.Content);
        Assert.Equal("W/\"2\"", editor.ETag);
        Assert.False(editor.HasConflict);
    }

    [Fact]
    public async Task Editing_a_published_message_can_only_narrow_visibility()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        composer.Visibility = "followers";
        var posted = await composer.PostAsync("Followers first");
        var card = app.Get<MessageServices>().Wrap(posted);

        var editor = (await card.BeginEditAsync())!;
        Assert.Equal([false, true, true], editor.VisibilityOptions.Select(o => o.IsEnabled));
        editor.Visibility = "public";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("visibility", editor.ErrorMessage);
        Assert.Equal("followers", app.Stored(posted.Id).Visibility);

        editor.Visibility = "private";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.True(editor.Saved);
        Assert.Equal("private", app.Stored(posted.Id).Visibility);
    }

    [Fact]
    public async Task Deleting_a_cross_posted_message_says_the_copies_go_too()
    {
        await using var app = await TestApp.StartAsync();
        app.Messages().AddIntegration(app.Server.Ada, "mastodon", "ada@mastodon.social", isDefault: true);
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();
        await timeline.Composer.PostAsync("Everywhere at once");
        var card = timeline.Items[0];
        await TestApp.Eventually(() => card.Syndication.Any(s => s.Status == "posted"), what: "the cross-post to finish");

        app.Dialogs.Answer(true);
        await card.DeleteCommand.ExecuteAsync(null);

        var dialog = Assert.Single(app.Dialogs.Shown);
        Assert.Contains("copies on other networks are always deleted too", dialog);
        Assert.Contains("purged after 30 days", dialog);
        Assert.Empty(timeline.Items);
        Assert.Equal("deleted", app.Stored(card.Id).Status);
        await TestApp.Eventually(() => app.Messages().Jobs.Any(j => j.Op == "delete" && j.Status == "posted"), what: "the remote copy to be deleted");
    }

    [Fact]
    public async Task Cancelling_the_delete_dialog_keeps_the_message()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();
        await timeline.Composer.PostAsync("Second thoughts");

        app.Dialogs.Answer(false);
        await timeline.Items[0].DeleteCommand.ExecuteAsync(null);

        Assert.Single(timeline.Items);
        Assert.Empty(app.State.RequestsTo("DELETE", "/v1/messages/"));
    }

    [Fact]
    public async Task Reporting_someone_elses_message_and_re_reporting_updates_it()
    {
        await using var app = await TestApp.StartAsync();
        var spam = await app.PostAsAsync(app.Server.Grace, "Buy now!!!");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();
        Assert.True(card.CanReport);
        Assert.Equal(["Spam", "Harassment", "Misinformation", "Inappropriate", "Illegal", "Other"],
            MessageItemViewModel.ReportReasons.Select(r => r.Label));

        await card.ReportCommand.ExecuteAsync(new ReportRequest("spam", "Link farm"));
        Assert.Equal("Thanks. We'll review this message.", card.StatusMessage);
        await card.ReportCommand.ExecuteAsync(new ReportRequest("other", null));
        Assert.Equal("Your report was updated.", card.StatusMessage);

        var report = app.Messages().Reports[(app.Server.Ada.Id, spam.Id)];
        Assert.Equal("other", report.Reason);
        Assert.Single(app.Messages().Reports);
    }

    [Fact]
    public async Task Copy_link_and_embed_code_and_create_list_from_message()
    {
        await using var app = await TestApp.StartAsync();
        var message = await app.PostAsAsync(app.Server.Grace, "Tea & <code> at 4");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single();

        card.CopyLinkCommand.Execute(null);
        Assert.Equal($"https://interlinedlist.com/@grace/m/{message.Id}", app.Clipboard.Text);
        Assert.Equal("Link copied.", card.StatusMessage);

        Assert.True(card.CanCopyEmbed);
        card.CopyEmbedCommand.Execute(null);
        Assert.StartsWith($"<blockquote class=\"interlinedlist-embed\" data-id=\"{message.Id}\"", app.Clipboard.Text);
        Assert.Contains("Tea &amp; &lt;code&gt; at 4", app.Clipboard.Text);
        Assert.Contains("(@grace)", app.Clipboard.Text);
        Assert.Contains("https://interlinedlist.com/embed/widgets.js", app.Clipboard.Text);

        card.CreateListFromMessageCommand.Execute(null);
        Assert.Equal(Pages.CreateFrom, app.Navigation.Current);
        var source = Assert.IsType<CreateFromSource>(app.Navigation.CurrentParameter);
        Assert.Equal("messages", source.Type);
        Assert.Equal([message.Id], source.Ids);
    }
}
