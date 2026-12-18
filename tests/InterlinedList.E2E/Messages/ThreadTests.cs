using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Messages;

public sealed class ThreadTests
{
    [Fact]
    public async Task Replying_from_a_card_opens_a_reply_composer_and_the_reply_shows_in_the_thread()
    {
        await using var app = await TestApp.StartAsync();
        var root = await app.PostAsAsync(app.Server.Grace, "What should I read next?");
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();

        timeline.Items[0].ReplyCommand.Execute(null);
        Assert.Equal(Pages.Compose, app.Navigation.Current);
        var parameter = Assert.IsType<ComposeParameter>(app.Navigation.CurrentParameter);
        var composer = await app.OpenComposerAsync(parameter);
        Assert.True(composer.IsReply);
        Assert.False(composer.CanSchedule);
        Assert.Equal("Reply", composer.PostButtonText);
        Assert.Equal("Replying to @grace", composer.ContextText);

        var reply = await composer.PostAsync("Try The Difference Engine.");
        Assert.Equal("reply", reply.Kind);
        Assert.Equal(root.Id, reply.ParentId);
        Assert.Contains($"\"parent_id\":\"{root.Id}\"", app.AdaPosts().Last().Body);

        var thread = app.Get<ThreadViewModel>();
        await thread.OnNavigatedToAsync(root.Id);
        Assert.Equal(root.Id, thread.Focus!.Id);
        Assert.Equal(1, thread.Focus.Replies);
        var entry = Assert.Single(thread.Replies);
        Assert.Equal("Try The Difference Engine.", entry.Item!.Content);
        Assert.Equal(1, entry.Depth);
    }

    [Fact]
    public async Task A_thread_updates_live_from_its_message_channel()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var composer = await app.OpenComposerAsync();
        var mine = await composer.PostAsync("Thoughts on analytical engines?");

        var thread = app.Get<ThreadViewModel>();
        await thread.OnNavigatedToAsync(mine.Id);
        Assert.Empty(thread.Replies);
        // The thread subscribes to msg/{id}, which every ticket grants through msg/*.
        await TestApp.Eventually(() => app.Server.Realtime.ConnectionCount > 0);
        await Task.Delay(300);

        await app.PostAsAsync(app.Server.Grace, "They're wonderful.", kind: "reply", parentId: mine.Id);
        await TestApp.Eventually(() => thread.Replies.Count == 1, what: "reply.created to reload the thread");
        Assert.Equal("They're wonderful.", thread.Replies[0].Item!.Content);

        await app.SendAsAsync(app.Server.Grace, HttpMethod.Put, $"/v1/messages/{mine.Id}/dig");
        await TestApp.Eventually(() => thread.Focus!.Digs == 1, what: "counts.updated");

        // Reply from the thread's own composer.
        thread.Composer.Text = "Agreed!";
        await thread.Composer.PostCommand.ExecuteAsync(null);
        Assert.Null(thread.Composer.ErrorMessage);
        await TestApp.Eventually(() => thread.Replies.Count == 2, what: "my reply in the thread");
        thread.OnNavigatedFrom();
    }

    [Fact]
    public async Task Deep_threads_stop_at_depth_six_with_continue_thread_and_deleted_replies_keep_their_children()
    {
        await using var app = await TestApp.StartAsync();
        var root = await app.PostAsAsync(app.Server.Grace, "Level 0");
        var parent = root.Id;
        var ids = new List<string>();
        for (var depth = 1; depth <= 8; depth++)
        {
            var reply = await app.PostAsAsync(depth % 2 == 0 ? app.Server.Grace : app.Server.Ada, $"Level {depth}", kind: "reply", parentId: parent);
            ids.Add(reply.Id);
            parent = reply.Id;
        }
        await app.SendAsAsync(app.Server.Ada, HttpMethod.Delete, $"/v1/messages/{ids[2]}"); // level 3 is Ada's
        await app.SignInAsync(realtime: false);

        var thread = app.Get<ThreadViewModel>();
        await thread.OnNavigatedToAsync(root.Id);
        Assert.Null(thread.ErrorMessage);
        Assert.Equal(6, thread.Replies.Count); // levels 1–6
        Assert.Equal([1, 2, 3, 4, 5, 6], thread.Replies.Select(r => r.Depth));
        Assert.True(thread.Replies[2].IsDeleted);
        Assert.Equal("Level 4", thread.Replies[3].Item!.Content); // replies under a deleted one stay
        var deepest = thread.Replies[5];
        Assert.True(deepest.ShowContinueThread);
        Assert.False(thread.Replies[4].ShowContinueThread);

        await thread.ContinueThreadCommand.ExecuteAsync(deepest);
        Assert.Equal(Pages.Thread, app.Navigation.Current);
        Assert.Equal(ids[5], app.Navigation.CurrentParameter);

        var sub = app.Get<ThreadViewModel>();
        await sub.OnNavigatedToAsync(ids[5]);
        Assert.Equal(6, sub.Ancestors.Count);
        Assert.True(sub.Ancestors[3].IsDeleted);
        Assert.Equal(["Level 7", "Level 8"], sub.Replies.Select(r => r.Item!.Content));
    }
}
