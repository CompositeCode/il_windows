using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Messages;

public sealed class DraftsAndScheduledTests
{
    [Fact]
    public async Task Typing_autosaves_a_draft_then_posting_consumes_it()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync(autosave: true);

        composer.Text = "Half a thought";
        await TestApp.Eventually(() => composer.DraftId is not null, what: "the draft to be created");
        var draftId = composer.DraftId!;
        Assert.Single(app.State.RequestsTo("POST", "/v1/me/drafts"));
        Assert.Equal(1, app.Get<Badges>().Drafts);

        composer.Text = "Half a thought, now whole";
        await TestApp.Eventually(() => app.State.RequestsTo("PATCH", $"/v1/me/drafts/{draftId}").Any(), what: "the draft to be updated");
        await TestApp.Eventually(() => app.Stored(draftId).Content == "Half a thought, now whole");
        Assert.Single(app.State.RequestsTo("POST", "/v1/me/drafts")); // created once, then patched

        var drafts = app.Get<DraftsViewModel>();
        await drafts.OnNavigatedToAsync(null);
        Assert.Equal("Half a thought, now whole", Assert.Single(drafts.Items).Content);

        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.Contains($"\"draft_id\":\"{draftId}\"", app.AdaPosts().Single().Body);
        Assert.Equal("published", app.Stored(draftId).Status);
        Assert.Equal(0, app.Get<Badges>().Drafts);

        await drafts.RefreshCommand.ExecuteAsync(null);
        Assert.True(drafts.IsEmpty);
    }

    [Fact]
    public async Task A_draft_can_be_continued_in_the_composer_or_published_from_the_drafts_page()
    {
        await using var app = await TestApp.StartAsync();
        await app.SendAsAsync(app.Server.Ada, HttpMethod.Post, "/v1/me/drafts", new { content = "Draft one #ideas", visibility = "followers", tags = new[] { "big ideas" } });
        await app.SendAsAsync(app.Server.Ada, HttpMethod.Post, "/v1/me/drafts", new { content = "Draft two" });
        await app.SignInAsync(realtime: false);
        var timeline = await app.OpenTimelineAsync();
        Assert.Equal(2, app.Get<Badges>().Drafts);

        var drafts = app.Get<DraftsViewModel>();
        await drafts.OnNavigatedToAsync(null);
        Assert.Equal(["Draft two", "Draft one #ideas"], drafts.Items.Select(d => d.Content));

        drafts.EditCommand.Execute(drafts.Items[1]);
        Assert.Equal(Pages.Compose, app.Navigation.Current);
        var composer = await app.OpenComposerAsync((ComposeParameter)app.Navigation.CurrentParameter!);
        Assert.Equal("Draft one #ideas", composer.Text);
        Assert.Equal("followers", composer.Visibility);
        Assert.Equal("big ideas", composer.ExtraTags);
        Assert.NotNull(composer.DraftId);

        await drafts.PublishCommand.ExecuteAsync(drafts.Items[0]);
        Assert.Null(drafts.ErrorMessage);
        Assert.Equal("Published.", drafts.StatusMessage);
        Assert.Single(drafts.Items);
        Assert.Equal(1, app.Get<Badges>().Drafts);
        Assert.Equal("Draft two", timeline.Items[0].Content); // shows up on Home
    }

    [Fact]
    public async Task Scheduling_then_publish_now_and_cancel_back_to_drafts()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.Plan = "standard";
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();

        composer.Text = "See you tomorrow";
        composer.IsScheduleEnabled = true;
        composer.ScheduledAt = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal("Schedule", composer.PostButtonText);
        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.StartsWith("Scheduled for", composer.StatusMessage);
        Assert.Equal("scheduled", composer.LastPosted!.Status);

        composer = await app.OpenComposerAsync();
        composer.Text = "Maybe later";
        composer.IsScheduleEnabled = true;
        composer.ScheduleDate = DateTimeOffset.Now.Date.AddDays(2);
        composer.ScheduleTime = new TimeSpan(10, 30, 0);
        Assert.NotNull(composer.ScheduledAt);
        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.Equal(2, app.Get<Badges>().Scheduled);

        var scheduled = app.Get<ScheduledViewModel>();
        await scheduled.OnNavigatedToAsync(null);
        Assert.Equal(["See you tomorrow", "Maybe later"], scheduled.Items.Select(i => i.Content));
        Assert.Equal(2, scheduled.Agenda.Count);
        Assert.Null(scheduled.UsageText); // Standard has no scheduled cap to show

        var drafts = app.Get<DraftsViewModel>();
        await drafts.OnNavigatedToAsync(null);
        Assert.Empty(drafts.Items);

        await scheduled.PublishNowCommand.ExecuteAsync(scheduled.Items[0]);
        Assert.Equal("published", app.Stored(FindId(app, "See you tomorrow")).Status);
        Assert.Equal(1, app.Get<Badges>().Scheduled);

        await scheduled.CancelCommand.ExecuteAsync(scheduled.Items[0]);
        Assert.Empty(scheduled.Items);
        Assert.Equal("Moved back to drafts.", scheduled.StatusMessage);
        Assert.Equal("Maybe later", Assert.Single(drafts.Items).Content); // the Drafts page picks it up
        Assert.Equal(0, app.Get<Badges>().Scheduled);
        drafts.OnNavigatedFrom();
    }

    [Fact]
    public async Task Rescheduling_changes_the_time_and_date_filters_narrow_the_list()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.Plan = "standard";
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        composer.Text = "Monday post";
        composer.IsScheduleEnabled = true;
        composer.ScheduledAt = DateTimeOffset.UtcNow.AddDays(3);
        await composer.PostCommand.ExecuteAsync(null);

        var scheduled = app.Get<ScheduledViewModel>();
        await scheduled.OnNavigatedToAsync(null);
        var item = scheduled.Items.Single();
        var later = DateTimeOffset.UtcNow.AddDays(10);
        await scheduled.RescheduleAsync(item, later);
        Assert.Null(scheduled.ErrorMessage);
        Assert.Equal(later.ToUnixTimeSeconds(), item.ScheduledAt!.Value.ToUnixTimeSeconds());

        await scheduled.ShowDayAsync(DateTimeOffset.UtcNow.AddDays(3));
        Assert.Empty(scheduled.Items);
        Assert.Contains("from=", app.State.RequestsTo("GET", "/v1/me/scheduled").Last().Query);
        await scheduled.ClearFilterCommand.ExecuteAsync(null);
        Assert.Single(scheduled.Items);
    }

    [Fact]
    public async Task Free_plan_scheduled_limit_is_shown_before_and_enforced()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        for (var i = 0; i < 2; i++)
        {
            var c = await app.OpenComposerAsync();
            c.Text = $"Scheduled {i}";
            c.IsScheduleEnabled = true;
            c.ScheduledAt = DateTimeOffset.UtcNow.AddDays(1 + i);
            await c.PostCommand.ExecuteAsync(null);
            Assert.Null(c.ErrorMessage);
        }
        await app.Session.RefreshCapabilitiesAsync();

        var scheduled = app.Get<ScheduledViewModel>();
        await scheduled.OnNavigatedToAsync(null);
        Assert.Equal("2 of 2 scheduled", scheduled.UsageText);
        Assert.True(scheduled.IsAtLimit);

        var composer = await app.OpenComposerAsync();
        composer.Text = "One too many";
        composer.IsScheduleEnabled = true;
        composer.ScheduledAt = DateTimeOffset.UtcNow.AddDays(5);
        Assert.Equal("Free plan: 2 of 2 scheduled messages used. Upgrade to Standard to schedule more.", composer.ScheduleLimitMessage);

        await composer.PostCommand.ExecuteAsync(null);
        Assert.Contains("Free plan can keep 2 scheduled messages", composer.ErrorMessage);
        Assert.Equal(2, app.Messages().Messages.Values.Count(m => m.Status == "scheduled"));

        // Posting now is still fine.
        composer.IsScheduleEnabled = false;
        composer.ScheduledAt = null;
        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.Equal("published", composer.LastPosted!.Status);
    }

    private static string FindId(TestApp app, string content) =>
        app.Messages().Messages.Values.Single(m => m.Content == content).Id;
}
