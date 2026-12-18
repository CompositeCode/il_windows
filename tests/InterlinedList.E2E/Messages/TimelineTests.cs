using InterlinedList.E2E.Support;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Messages;

public sealed class TimelineTests
{
    [Fact]
    public async Task Posting_from_the_inline_composer_puts_the_message_at_the_top_of_the_timeline()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "Earlier message from Grace");
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();
        Assert.Equal("following", timeline.SelectedTab);
        Assert.Single(timeline.Items);

        var posted = await timeline.Composer.PostAsync("Hello from Windows #first");

        Assert.Equal("Hello from Windows #first", timeline.Items[0].Content);
        Assert.Equal(posted.Id, timeline.Items[0].Id);
        Assert.True(timeline.Items[0].IsOwn);
        Assert.Equal("", timeline.Composer.Text);
        Assert.Equal("Posted.", timeline.Composer.StatusMessage);
        var compose = Assert.Single(app.AdaPosts());
        Assert.True(Guid.TryParse(compose.Headers["Idempotency-Key"], out _));
        Assert.Contains("\"visibility\":\"public\"", compose.Body);

        // My own post doesn't light up the "new messages" pill.
        await Task.Delay(300);
        Assert.Equal(0, timeline.NewMessagesCount);
        Assert.Equal(0, app.Get<Badges>().NewTimelineMessages);
    }

    [Fact]
    public async Task Someone_elses_post_shows_the_new_messages_pill_and_inserts_on_click()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "First");
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();
        var firstCard = timeline.Items[0];

        await app.PostAsAsync(app.Server.Grace, "Second, live");
        await app.PostAsAsync(app.Server.Grace, "Third, live");

        await TestApp.Eventually(() => timeline.NewMessagesCount == 2, what: "the pill to count two");
        Assert.Equal("2 new messages", timeline.NewMessagesText);
        Assert.Equal(2, app.Get<Badges>().NewTimelineMessages);
        Assert.Single(timeline.Items); // not inserted until asked

        await timeline.ShowNewMessagesCommand.ExecuteAsync(null);

        Assert.Equal(["Third, live", "Second, live", "First"], timeline.Items.Select(i => i.Content));
        Assert.Same(firstCard, timeline.Items[2]); // existing cards stay, so the scroll position holds
        Assert.Equal(0, timeline.NewMessagesCount);
        Assert.Equal(0, app.Get<Badges>().NewTimelineMessages);
    }

    [Fact]
    public async Task After_a_reconnect_the_timeline_catches_up_with_timeline_updates()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "Before");
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();

        // Arrives without a realtime hint (as if the socket was down).
        var store = app.Messages();
        store.Add(new FakeServer.Endpoints.Messages.FakeMessage
        {
            Id = FakeServer.FakeIds.New("m_"), AuthorId = app.Server.Grace.Id, Content = "Missed while offline",
            PublishedAt = DateTimeOffset.UtcNow,
        });
        app.Server.Realtime.DropAll();

        await TestApp.Eventually(() => timeline.NewMessagesCount == 1, TimeSpan.FromSeconds(10), "catch-up");
        var updates = Assert.Single(app.State.RequestsTo("GET", "/v1/timeline/updates"));
        Assert.Contains("since=" + timeline.Items[0].Id, updates.Query);
    }

    [Fact]
    public async Task Default_tab_and_page_size_come_from_preferences_and_the_last_tab_is_remembered()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.AppSettings["default_timeline_tab"] = "everything";
        app.Server.Ada.AppSettings["remember_timeline_tab"] = true;
        app.Server.Ada.AppSettings["messages_per_page"] = 10L;
        for (var i = 0; i < 12; i++) await app.PostAsAsync(app.Server.Grace, $"Public {i}");
        await app.SignInAsync(realtime: false);

        var timeline = await app.OpenTimelineAsync();
        Assert.Equal("everything", timeline.SelectedTab);
        Assert.Equal(10, timeline.Items.Count);
        Assert.True(timeline.HasMore);
        Assert.Contains("limit=10", app.State.RequestsTo("GET", "/v1/timeline").Last().Query);

        await timeline.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(12, timeline.Items.Count);
        Assert.False(timeline.HasMore);

        timeline.SelectTabCommand.Execute("mine");
        await TestApp.Eventually(() => app.State.RequestsTo("PATCH", "/v1/me/settings").Any(), what: "the tab to be saved");
        Assert.Contains("\"default_timeline_tab\":\"mine\"", app.State.RequestsTo("PATCH", "/v1/me/settings").Single().Body);
        await TestApp.Eventually(() => !timeline.IsBusy && timeline.IsEmpty, what: "the Mine tab to load");
        // The request is recorded before the handler finishes, so wait for the stored value.
        await TestApp.Eventually(() => app.Server.Ada.AppSettings["default_timeline_tab"] as string == "mine", what: "the tab to be stored");
    }

    [Fact]
    public async Task Private_and_followers_messages_follow_the_tab_rules()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "For followers", visibility: "followers");
        await app.PostAsAsync(app.Server.Grace, "Grace only", visibility: "private");
        await app.SignInAsync(realtime: false);

        var timeline = await app.OpenTimelineAsync();
        Assert.Equal(["For followers"], timeline.Items.Select(i => i.Content));
        Assert.Equal("Followers only", timeline.Items[0].VisibilityLabel);
        Assert.False(timeline.Items[0].CanCopyEmbed);
        Assert.False(timeline.Items[0].CanPush);

        timeline.SelectTabCommand.Execute("everything");
        await TestApp.Eventually(() => !timeline.IsBusy && timeline.IsEmpty, what: "Everything to show public messages only");
    }
}
