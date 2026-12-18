using InterlinedList.Api.Clients;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.SettingsTests;

public sealed class PrivacySettingsTests
{
    [Fact]
    public async Task Privacy_toggles_are_written_to_settings()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<PrivacySectionViewModel>();
        Assert.False(vm.IsPrivate);
        Assert.Equal("mutuals", vm.DmPolicy);
        Assert.True(vm.Discoverable);

        vm.IsPrivate = true;
        vm.DmPolicy = "anyone";
        vm.MentionPolicy = "nobody";
        vm.Discoverable = false;
        vm.Noindex = true;
        await vm.WhenSavedAsync();

        var ada = app.Server.Ada;
        Assert.True(ada.IsPrivate);
        Assert.Equal("anyone", ada.AppSettings["dm_policy"]);
        Assert.Equal("nobody", ada.AppSettings["mention_policy"]);
        Assert.Equal(false, ada.AppSettings["discoverable"]);
        Assert.Equal(true, ada.AppSettings["noindex"]);
        Assert.Contains("\"is_private\":true", app.State.RequestsTo("PATCH", "/v1/me/settings").First().Body);
        Assert.True(app.Session.Settings?.Projected.IsPrivate);

        await vm.LoadAsync(force: true);
        Assert.True(vm.IsPrivate); // read back as private_account
        Assert.Equal("nobody", vm.MentionPolicy);
    }

    [Fact]
    public async Task Blocked_accounts_can_be_unblocked()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        await app.Get<PrivacyClient>().BlockAsync(app.Server.Grace.Id);
        var vm = await app.SectionAsync<PrivacySectionViewModel>();
        var grace = Assert.Single(vm.Blocked);
        Assert.Equal("Grace Hopper (@grace)", grace.Display);

        app.Dialogs.Answer(true);
        await vm.UnblockCommand.ExecuteAsync(grace);
        Assert.Empty(vm.Blocked);
        lock (app.State.Gate) Assert.DoesNotContain((app.Server.Ada.Id, app.Server.Grace.Id), app.State.Social().Blocks);
    }

    [Fact]
    public async Task Muted_accounts_show_expiry_can_change_it_and_unmute()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        await app.Get<PrivacyClient>().MuteAsync(app.Server.Grace.Id, DateTimeOffset.UtcNow.AddDays(1));
        var vm = await app.SectionAsync<PrivacySectionViewModel>();
        var grace = Assert.Single(vm.Muted);
        Assert.NotNull(grace.MutedUntil);
        Assert.StartsWith("Muted until", grace.MuteText);

        await vm.SetMuteDurationAsync(grace, "forever");
        Assert.Null(vm.Muted[0].MutedUntil);
        lock (app.State.Gate) Assert.Null(app.State.Social().Mutes[(app.Server.Ada.Id, app.Server.Grace.Id)]);

        await vm.UnmuteCommand.ExecuteAsync(vm.Muted[0]);
        Assert.Empty(vm.Muted);
        lock (app.State.Gate) Assert.DoesNotContain(app.State.Social().Mutes.Keys, k => k.Muter == app.Server.Ada.Id);
    }

    [Fact]
    public async Task Muted_words_with_duration_whole_word_and_removal()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<PrivacySectionViewModel>();

        vm.NewMutedWord = new string('w', 101);
        await vm.AddMutedWordCommand.ExecuteAsync(null);
        Assert.Contains("100", vm.ErrorMessage);

        vm.NewMutedWord = "#spoilers";
        vm.NewMutedWordDuration = "7d";
        vm.NewMutedWordWholeWord = true;
        await vm.AddMutedWordCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        var word = Assert.Single(vm.MutedWords);
        Assert.Equal("#spoilers", word.Phrase);
        Assert.True(word.WholeWord);
        Assert.InRange((word.Until!.Value - DateTimeOffset.UtcNow).TotalDays, 6.9, 7.1);
        Assert.StartsWith("Whole word · Until", word.Detail);
        Assert.Equal("", vm.NewMutedWord);

        vm.NewMutedWord = "politics";
        await vm.AddMutedWordCommand.ExecuteAsync(null); // forever (the default)
        Assert.Null(vm.MutedWords.Single(w => w.Phrase == "politics").Until);
        Assert.Contains("\"until\":null", app.LastRequest("POST", "/v1/me/muted-words").Body);

        vm.NewMutedWord = "#SPOILERS";
        await vm.AddMutedWordCommand.ExecuteAsync(null);
        Assert.Contains("already muted", vm.ErrorMessage);

        await vm.RemoveMutedWordCommand.ExecuteAsync(word);
        Assert.Single(vm.MutedWords);
        Assert.Single(app.StateOf(app.Server.Ada).MutedWords);
    }

    [Fact]
    public async Task Follow_requests_are_approved_or_rejected_and_update_the_badge()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var social = app.State.Social();
        var (ada, grace, mfa) = (app.Server.Ada.Id, app.Server.Grace.Id, app.Server.Mfa.Id);
        lock (app.State.Gate)
        {
            social.FollowRequests.Add((grace, ada));
            social.FollowRequests.Add((mfa, ada));
            social.FollowRequests.Add((ada, grace));
        }
        var badges = app.Get<Badges>();

        var vm = await app.SectionAsync<PrivacySectionViewModel>();
        Assert.Equal(2, vm.IncomingRequests.Count);
        Assert.Single(vm.OutgoingRequests);
        Assert.Equal(2, badges.FollowRequests);

        await vm.ApproveRequestCommand.ExecuteAsync(vm.IncomingRequests.First(p => p.Handle == "grace"));
        Assert.Equal(1, badges.FollowRequests);
        Assert.True(social.IsFollowing(grace, ada));

        await vm.RejectRequestCommand.ExecuteAsync(vm.IncomingRequests.Single());
        Assert.Empty(vm.IncomingRequests);
        Assert.Equal(0, badges.FollowRequests);
        Assert.False(social.IsFollowing(mfa, ada));
    }
}
