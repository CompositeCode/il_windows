using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.Presentation.Messages;

namespace InterlinedList.E2E.Messages;

public sealed class ComposerTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public async Task Counter_uses_the_personal_limit_and_over_limit_disables_post()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.AppSettings["message_soft_limit"] = 120L;
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();

        composer.Text = "héllo 👋🏽";
        Assert.Equal(7, composer.CharacterCount); // graphemes, not UTF-16 units
        Assert.Equal("7 / 120", composer.CounterText);
        Assert.True(composer.PostCommand.CanExecute(null));

        composer.Text = new string('a', 121);
        Assert.True(composer.IsOverLimit);
        Assert.Contains("1 characters over your limit of 120", composer.ValidationMessage);
        Assert.False(composer.PostCommand.CanExecute(null));

        composer.Text = "ok";
        composer.ExtraTags = string.Join(",", Enumerable.Range(1, 11).Select(i => "tag" + i));
        Assert.Equal("Use up to 10 extra tags.", composer.ValidationMessage);
        composer.ExtraTags = "machine learning, history";
        composer.ContentWarning = new string('w', 201);
        Assert.Equal("Keep the content warning to 200 characters.", composer.ValidationMessage);
        composer.ContentWarning = "spoilers";
        Assert.Null(composer.ValidationMessage);

        var posted = await composer.PostAsync("ok");
        Assert.Equal(["machine learning", "history"], app.Stored(posted.Id).ExtraTags);
        Assert.Equal("spoilers", posted.ContentWarning);
    }

    [Fact]
    public async Task Images_upload_with_alt_text_and_a_video_cant_join_them()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();

        app.Files.Picks.Enqueue([
            new("cat.png", "image/png", Png.Length, () => new MemoryStream(Png)),
            new("dog.png", "image/png", Png.Length, () => new MemoryStream(Png)),
        ]);
        await composer.AddMediaCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.Equal(2, composer.MediaItems.Count);
        Assert.All(composer.MediaItems, m => Assert.True(m.IsReady));
        Assert.All(composer.MediaItems, m => Assert.StartsWith("md_", m.MediaId));

        app.Files.QueueFile("clip.mp4", Png);
        await composer.AddMediaCommand.ExecuteAsync(null);
        Assert.Equal("Add up to 8 images or 1 video.", composer.ErrorMessage);
        Assert.Equal(2, composer.MediaItems.Count);

        composer.MediaItems[0].AltText = "A cat asleep on a keyboard";
        var posted = await composer.PostAsync("Pets of the lab");

        var altPatch = Assert.Single(app.State.RequestsTo("PATCH", "/v1/media/"));
        Assert.Contains("A cat asleep on a keyboard", altPatch.Body);
        Assert.Equal(2, posted.Media.Count);
        Assert.Equal("A cat asleep on a keyboard", posted.Media[0].AltText);

        var card = app.Get<MessageServices>().Wrap(posted);
        Assert.True(card.HasMedia);
        Assert.Equal("A cat asleep on a keyboard", card.Media[0].Description);
        Assert.Equal("Image", card.Media[1].Description);
    }

    [Fact]
    public async Task Removing_media_and_the_image_count_limit()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        app.Files.Picks.Enqueue(Enumerable.Range(0, 9).Select(i => new Presentation.Services.PickedFile($"p{i}.png", "image/png", Png.Length, () => new MemoryStream(Png))).ToList());
        await composer.AddMediaCommand.ExecuteAsync(null);
        Assert.Equal("Add up to 8 images.", composer.ErrorMessage);
        Assert.Empty(composer.MediaItems);

        app.Files.QueueFile("clip.mp4", Png);
        await composer.AddMediaCommand.ExecuteAsync(null);
        var video = Assert.Single(composer.MediaItems);
        Assert.True(video.IsVideo);
        composer.RemoveMediaCommand.Execute(video);
        Assert.Empty(composer.MediaItems);
        Assert.False(composer.PostCommand.CanExecute(null)); // nothing to post
    }

    [Fact]
    public async Task Cross_post_targets_default_from_settings_and_a_failed_copy_can_be_retried()
    {
        await using var app = await TestApp.StartAsync();
        var store = app.Messages();
        var bluesky = store.AddIntegration(app.Server.Ada, "bluesky", "ada.bsky.social", isDefault: true);
        var mastodon = store.AddIntegration(app.Server.Ada, "mastodon", "ada@hachyderm.io", charLimit: 1000);
        store.FailingPlatforms.Add("bluesky");
        await app.SignInAsync();
        var timeline = await app.OpenTimelineAsync();
        var composer = timeline.Composer;

        Assert.Equal(2, composer.CrossPostTargets.Count);
        Assert.True(composer.CrossPostTargets.Single(t => t.Id == bluesky.Id).IsSelected);
        Assert.False(composer.CrossPostTargets.Single(t => t.Id == mastodon.Id).IsSelected);
        Assert.Equal(300, composer.TightestTargetLimit);
        Assert.Equal("Bluesky: 300", composer.TightestTargetText);

        composer.Visibility = "followers";
        Assert.False(composer.CanCrossPost);
        Assert.Null(composer.TightestTargetLimit);
        composer.Visibility = "public";

        await composer.PostAsync("Hello, fediverse and friends");
        Assert.Contains($"\"account_id\":\"{bluesky.Id}\"", app.AdaPosts().Single().Body);
        var card = timeline.Items[0];
        var copy = Assert.Single(card.Syndication);
        Assert.Equal("Bluesky", copy.PlatformLabel);

        await TestApp.Eventually(() => copy.Status == "failed", what: "syndication.updated with the failure");
        Assert.True(copy.CanRetry);
        Assert.Equal("Bluesky: failed (remote_error)", copy.Label);

        var failures = app.Get<CrossPostFailuresViewModel>();
        await failures.OnNavigatedToAsync(null);
        Assert.Equal(1, failures.FailureCount);
        Assert.Equal(card.Id, failures.Failures.Single().MessageId);

        store.FailingPlatforms.Clear();
        await card.RetrySyndicationCommand.ExecuteAsync(copy);
        Assert.Null(card.ErrorMessage);
        Assert.True(copy.IsPending);
        await TestApp.Eventually(() => copy.Status == "posted", what: "the retry to succeed");
        Assert.Equal($"https://bluesky.example/{card.Id}", copy.ExternalUrl);

        await failures.LoadCommand.ExecuteAsync(null);
        Assert.Empty(failures.Failures);
    }

    [Fact]
    public async Task Split_preview_shows_how_many_parts_a_long_message_becomes()
    {
        await using var app = await TestApp.StartAsync();
        var bluesky = app.Messages().AddIntegration(app.Server.Ada, "bluesky", "ada.bsky.social");
        app.Server.Ada.AppSettings["default_syndication_targets"] = System.Text.Json.JsonSerializer.SerializeToElement(new[] { bluesky.Id });
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        Assert.True(composer.CrossPostTargets.Single().IsSelected);

        composer.Text = "short";
        Assert.False(composer.WillSplit);

        composer.Text = string.Join(' ', Enumerable.Repeat("word", 100)); // 499 characters
        Assert.True(composer.WillSplit);
        Assert.False(composer.IsOverLimit);
        await TestApp.Eventually(() => composer.SplitSummary is not null, what: "the split preview");
        Assert.Equal("Auto-threads as 2 parts on Bluesky", composer.SplitSummary);
        Assert.Equal(2, composer.SplitTargets.Single().Parts.Count);
        var request = app.State.RequestsTo("POST", "/v1/messages:split-preview").Last();
        Assert.Contains(bluesky.Id, request.Body);

        composer.Text = "short again";
        await TestApp.Eventually(() => composer.SplitSummary is null, what: "the preview to clear");
    }

    [Fact]
    public async Task A_retried_post_after_a_lost_response_is_replayed_not_posted_twice()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        app.Messages().LoseNextComposeResponse = true;

        composer.Text = "Only once, please";
        await composer.PostCommand.ExecuteAsync(null);
        Assert.Equal("InterlinedList is busy. Try again.", composer.ErrorMessage);
        Assert.Equal("Only once, please", composer.Text); // nothing lost
        Assert.NotNull(composer.PendingIdempotencyKey);

        await composer.PostCommand.ExecuteAsync(null);
        Assert.Null(composer.ErrorMessage);
        Assert.True(composer.WasReplayed);

        var posts = app.AdaPosts().ToList();
        Assert.Equal(2, posts.Count);
        Assert.Equal(posts[0].Headers["Idempotency-Key"], posts[1].Headers["Idempotency-Key"]);
        Assert.Single(app.Messages().Messages.Values, m => m.Content == "Only once, please");

        // A new message gets a new key.
        await composer.PostAsync("Another one");
        Assert.NotEqual(posts[0].Headers["Idempotency-Key"], app.AdaPosts().Last().Headers["Idempotency-Key"]);
    }

    [Fact]
    public async Task Restricted_standing_disables_posting_with_a_reason()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.Standing = "restricted";
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();

        composer.Text = "Can I post?";
        Assert.False(composer.PostCommand.CanExecute(null));
        Assert.Equal("Your account is restricted to reading, so you can't post.", composer.GateMessage);

        var card = app.Get<MessageServices>().Wrap(await app.PostAsAsync(app.Server.Grace, "Hi"));
        Assert.False(card.CanReply);
        Assert.False(card.CanPush);
        Assert.False(card.CanDig);
    }

    [Fact]
    public async Task Unverified_email_blocks_posting_until_verified()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.EmailVerified = false;
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        composer.Text = "Hello?";
        Assert.Equal("Verify your email to post.", composer.GateMessage);
        Assert.False(composer.PostCommand.CanExecute(null));

        app.Server.Ada.EmailVerified = true;
        await app.Session.RefreshCapabilitiesAsync();
        composer.Revalidate();
        Assert.Null(composer.GateMessage);
        Assert.True(composer.PostCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rate_limits_say_when_posting_is_allowed_again()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var composer = await app.OpenComposerAsync();
        app.State.Faults.Enqueue(new InjectedFault("POST", "/v1/messages", 429, "rate_limited", "Slow down.", 240));

        composer.Text = "Too fast";
        await composer.PostCommand.ExecuteAsync(null);

        Assert.Equal("You can post again in 4 minutes.", composer.ErrorMessage);
        Assert.Empty(app.Messages().Messages);
    }

    [Fact]
    public async Task Hashtags_link_to_a_tag_page_that_can_be_followed()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "New #Music from the lab");
        await app.PostAsAsync(app.Server.Grace, "Nothing tagged");
        await app.SignInAsync(realtime: false);
        var card = (await app.OpenTimelineAsync()).Items.Single(i => i.Content.Contains("#Music"));
        Assert.Equal(["#music"], card.Tags);

        card.OpenTagCommand.Execute("#Music");
        Assert.Equal("Music", app.Navigation.CurrentParameter);
        var tag = app.Get<TagViewModel>();
        await tag.OnNavigatedToAsync(app.Navigation.CurrentParameter);
        Assert.Equal("#music", tag.Title);
        Assert.Equal("New #Music from the lab", Assert.Single(tag.Items).Content);
        Assert.False(tag.IsFollowing);
        Assert.Contains(tag.Trending, t => t.Tag == "music");

        await tag.ToggleFollowCommand.ExecuteAsync(null);
        Assert.True(tag.IsFollowing);
        Assert.Equal("Following", tag.FollowButtonText);
        Assert.Contains("music", tag.FollowedTags);
        Assert.Single(app.State.RequestsTo("PUT", "/v1/me/tag-follows/music"));

        await tag.ToggleFollowCommand.ExecuteAsync(null);
        Assert.False(tag.IsFollowing);
        Assert.Empty(app.Messages().TagFollows[app.Server.Ada.Id]);
    }

    [Fact]
    public async Task Tag_autocomplete_and_link_preview_while_typing()
    {
        await using var app = await TestApp.StartAsync();
        await app.PostAsAsync(app.Server.Grace, "#mathematics is fun");
        await app.SignInAsync();
        var composer = await app.OpenComposerAsync();

        composer.Text = "I love #mat";
        await composer.UpdateSuggestionsAsync(composer.Text.Length);
        Assert.Equal("mathematics", Assert.Single(composer.TagSuggestions).Tag);
        var caret = composer.AcceptSuggestion("mathematics");
        Assert.Equal("I love #mathematics ", composer.Text);
        Assert.Equal(composer.Text.Length, caret);

        composer.Text += "see https://example.org/engines";
        // 202 first, then link_preview.ready on the user channel fills the card.
        await TestApp.Eventually(() => composer.LinkPreview is not null, what: "the link preview");
        Assert.Equal("Example: example.org", composer.LinkPreview!.Title);
        Assert.Single(app.State.RequestsTo("GET", "/v1/link-previews"));

        composer.RemoveLinkPreviewCommand.Execute(null);
        var posted = await composer.PostAsync(composer.Text);
        Assert.Contains("\"link_preview\":false", app.AdaPosts().Single().Body);
        Assert.Contains("mathematics", posted.Tags.Select(t => t.Tag));
    }
}
