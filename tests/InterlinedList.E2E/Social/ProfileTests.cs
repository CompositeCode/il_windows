using InterlinedList.Core.Links;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.FakeServer.Endpoints.Social;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;

namespace InterlinedList.E2E.Social;

public sealed class ProfileTests
{
    private static async Task<(TestApp App, ProfileViewModel Vm)> OpenAsync(string? who, string email = "ada@example.com")
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync(email, realtime: false);
        var vm = app.Get<ProfileViewModel>();
        await vm.OnNavigatedToAsync(who);
        Assert.Null(vm.ErrorMessage);
        return (app, vm);
    }

    [Fact]
    public async Task Profile_shows_header_counts_follows_you_and_posts()
    {
        var (app, vm) = await OpenAsync("grace");
        await using var _ = app;

        Assert.Equal("Grace Hopper", vm.DisplayName);
        Assert.Equal("@grace", vm.HandleText);
        Assert.Equal("Rear admiral. Compilers. Nanoseconds.", vm.Bio);
        Assert.False(vm.IsMe);
        Assert.True(vm.FollowsYou);
        Assert.Equal("Follow", vm.FollowLabel);
        Assert.Equal(1, vm.FollowersCount);
        Assert.Equal(2, vm.FollowingCount);
        Assert.Equal(ProfileViewModel.TabPosts, vm.SelectedTab);
        Assert.Equal(2, vm.Messages.Count);
        Assert.DoesNotContain(vm.Tabs, t => t.Value == ProfileViewModel.TabRequests);
    }

    [Fact]
    public async Task Profile_tabs_load_replies_media_dug_graph_lists_documents_and_blog()
    {
        var (app, vm) = await OpenAsync("grace");
        await using var _ = app;

        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabReplies);
        Assert.Equal("Agreed, Ada!", Assert.Single(vm.Messages).Content);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabMedia);
        Assert.Single(vm.Messages);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabFollowers);
        Assert.Equal("barbara", Assert.Single(vm.People).Handle);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabFollowing);
        Assert.Equal(["ada", "ken"], vm.People.Select(p => p.Handle).Order().ToArray());
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabLists);
        Assert.Equal("Programming languages", Assert.Single(vm.Lists).Title);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabDocuments);
        Assert.Equal("Compiler notes", Assert.Single(vm.Documents).Title);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabBlog);
        Assert.Equal(3, vm.BlogPosts.Count);
        vm.OpenBlogPostCommand.Execute(vm.BlogPosts[0]);
        Assert.Equal(Pages.BlogPost, app.Navigation.Current);
        Assert.Equal(new AppRoute.MemberBlog("grace", "the-first-bug", null), app.Navigation.CurrentParameter);

        var ada = app.Get<ProfileViewModel>();
        await ada.OnNavigatedToAsync("ada");
        await ada.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabDug);
        Assert.Equal("Compilers translate ideas into machines #compilers", Assert.Single(ada.Messages).Content);
    }

    [Fact]
    public async Task Following_a_public_account_and_unfollowing()
    {
        var (app, vm) = await OpenAsync("ken");
        await using var _ = app;
        var ken = app.State.UserByHandle("ken")!;
        Assert.Equal("Follow", vm.FollowLabel);

        await vm.ToggleFollowCommand.ExecuteAsync(null);
        Assert.Equal("Following", vm.FollowLabel);
        Assert.True(app.State.Social().IsFollowing(app.Server.Ada.Id, ken.Id));
        Assert.Equal(2, vm.FollowersCount);
        Assert.Contains(app.State.Social().Notifications, n => n.UserId == ken.Id && n.Category == "social.follow");

        await vm.ToggleFollowCommand.ExecuteAsync(null);
        Assert.Equal("Follow", vm.FollowLabel);
        Assert.False(app.State.Social().IsFollowing(app.Server.Ada.Id, ken.Id));
    }

    [Fact]
    public async Task Following_a_private_account_sends_a_request()
    {
        var (app, vm) = await OpenAsync("lin");
        await using var _ = app;
        Assert.True(vm.IsPrivate);
        Assert.Equal("Request to follow", vm.FollowLabel);
        Assert.Empty(vm.Messages); // private: posts hidden until approved

        await vm.ToggleFollowCommand.ExecuteAsync(null);
        Assert.Equal("pending", vm.Following);
        Assert.Equal("Requested", vm.FollowLabel);
        var lin = app.State.UserByHandle("lin")!;
        Assert.True(app.State.Social().IsRequested(app.Server.Ada.Id, lin.Id));
        Assert.Contains(app.State.Social().Notifications, n => n.UserId == lin.Id && n.Category == "social.follow_request");

        // Withdraw the request.
        await vm.ToggleFollowCommand.ExecuteAsync(null);
        Assert.Equal("Request to follow", vm.FollowLabel);
        Assert.False(app.State.Social().IsRequested(app.Server.Ada.Id, lin.Id));
    }

    [Fact]
    public async Task A_private_account_approves_a_follow_request()
    {
        await using var app = await TestApp.StartAsync();
        var lin = app.State.UserByHandle("lin")!;
        lock (app.State.Gate) app.State.Social().FollowRequests.Add((app.Server.Ada.Id, lin.Id));
        await app.SignInAsync(SocialSeed.LinEmail, realtime: false);
        var vm = app.Get<ProfileViewModel>();
        await vm.OnNavigatedToAsync(null);

        Assert.True(vm.IsMe);
        Assert.Contains(vm.Tabs, t => t.Value == ProfileViewModel.TabRequests);
        Assert.Equal(1, vm.IncomingRequestCount);
        await TestApp.Eventually(() => app.Get<Badges>().FollowRequests == 1);

        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabRequests);
        var ada = Assert.Single(vm.IncomingRequests);
        await vm.ApproveRequestCommand.ExecuteAsync(ada);

        Assert.Empty(vm.IncomingRequests);
        Assert.True(app.State.Social().IsFollowing(app.Server.Ada.Id, lin.Id));
        Assert.Contains(app.State.Social().Notifications, n => n.UserId == app.Server.Ada.Id && n.Category == "social.follow_approved");
        await TestApp.Eventually(() => app.Get<Badges>().FollowRequests == 0);
    }

    [Fact]
    public async Task A_private_account_rejects_a_follow_request_and_the_requester_sees_follow_again()
    {
        await using var app = await TestApp.StartAsync();
        var lin = app.State.UserByHandle("lin")!;
        lock (app.State.Gate) app.State.Social().FollowRequests.Add((app.Server.Ada.Id, lin.Id));
        await app.SignInAsync(SocialSeed.LinEmail, realtime: false);
        var vm = app.Get<ProfileViewModel>();
        await vm.OnNavigatedToAsync(null);
        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabRequests);

        await vm.RejectRequestCommand.ExecuteAsync(vm.IncomingRequests[0]);
        Assert.Empty(vm.IncomingRequests);
        Assert.False(app.State.Social().IsRequested(app.Server.Ada.Id, lin.Id));
        Assert.False(app.State.Social().IsFollowing(app.Server.Ada.Id, lin.Id));

        await app.SignInAsync(realtime: false);
        var adaView = app.Get<ProfileViewModel>();
        await adaView.OnNavigatedToAsync("lin");
        Assert.Equal("Request to follow", adaView.FollowLabel);
    }

    [Fact]
    public async Task Outgoing_requests_can_be_withdrawn_from_my_profile()
    {
        await using var app = await TestApp.StartAsync();
        var lin = app.State.UserByHandle("lin")!;
        lock (app.State.Gate) app.State.Social().FollowRequests.Add((app.Server.Ada.Id, lin.Id));
        await app.SignInAsync(realtime: false);
        var vm = app.Get<ProfileViewModel>();
        await vm.OnNavigatedToAsync(null);
        Assert.Equal(1, vm.OutgoingRequestCount);

        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabRequests);
        await vm.CancelRequestCommand.ExecuteAsync(Assert.Single(vm.OutgoingRequests));
        Assert.Empty(vm.OutgoingRequests);
        Assert.False(app.State.Social().IsRequested(app.Server.Ada.Id, lin.Id));
    }

    [Fact]
    public async Task I_can_remove_a_follower()
    {
        var (app, vm) = await OpenAsync(null);
        await using var _ = app;
        Assert.True(vm.IsMe);

        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabFollowers);
        var grace = Assert.Single(vm.People);
        app.Dialogs.Answer(true);
        await vm.RemoveFollowerCommand.ExecuteAsync(grace);

        Assert.Empty(vm.People);
        Assert.False(app.State.Social().IsFollowing(app.Server.Grace.Id, app.Server.Ada.Id));
    }

    [Fact]
    public async Task My_profile_offers_edit_profile()
    {
        var (app, vm) = await OpenAsync(null);
        await using var _ = app;
        Assert.Equal("Ada Lovelace", vm.DisplayName);
        Assert.False(vm.CanFollow);

        vm.EditProfileCommand.Execute(null);
        Assert.Equal(Pages.Settings, app.Navigation.Current);
        Assert.Equal("profile", app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Block_asks_first_then_blocks_and_unblocks()
    {
        var (app, vm) = await OpenAsync("grace");
        await using var _ = app;

        app.Dialogs.Answer(false);
        await vm.ToggleBlockCommand.ExecuteAsync(null);
        Assert.False(vm.IsBlocking);
        Assert.Empty(app.State.RequestsTo("PUT", "/v1/me/blocks"));

        app.Dialogs.Answer(true);
        await vm.ToggleBlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsBlocking);
        Assert.False(vm.FollowsYou); // blocking removes the follow
        Assert.False(vm.CanFollow);
        Assert.Contains(app.Dialogs.Shown, s => s.StartsWith("Block @grace?"));

        await vm.ToggleBlockCommand.ExecuteAsync(null);
        Assert.False(vm.IsBlocking);
        Assert.Equal("Unblocked @grace.", vm.StatusMessage);
    }

    [Fact]
    public async Task Mute_and_unmute()
    {
        var (app, vm) = await OpenAsync("ken");
        await using var _ = app;

        await vm.ToggleMuteCommand.ExecuteAsync(null);
        Assert.True(vm.IsMuting);
        Assert.True(app.State.Social().IsMuting(app.Server.Ada.Id, vm.Profile!.Id));
        var mutes = await app.Get<InterlinedList.Api.Clients.UsersClient>().GetMutesAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal("ken", Assert.Single(mutes.Data).Handle);

        await vm.ToggleMuteCommand.ExecuteAsync(null);
        Assert.False(vm.IsMuting);
    }

    [Fact]
    public async Task Report_a_user_with_a_reason()
    {
        var (app, vm) = await OpenAsync("ken");
        await using var _ = app;
        Assert.Equal(6, vm.ReportReasons.Count);

        vm.ReportReason = "harassment";
        vm.ReportDetail = "Repeated unwanted replies.";
        await vm.ReportCommand.ExecuteAsync(null);

        var report = Assert.Single(app.State.Social().Reports);
        Assert.Equal("harassment", report.Reason);
        Assert.Equal("Repeated unwanted replies.", report.Detail);
        Assert.Equal("Thanks. We'll review your report.", vm.StatusMessage);
        Assert.NotNull(Assert.Single(app.State.RequestsTo("POST", "/v1/users/")).Headers.GetValueOrDefault("Idempotency-Key"));
    }

    [Fact]
    public async Task A_private_accounts_graph_is_hidden_from_strangers()
    {
        var (app, vm) = await OpenAsync("lin");
        await using var _ = app;

        await vm.SelectTabCommand.ExecuteAsync(ProfileViewModel.TabFollowers);
        Assert.Equal("This account is private.", vm.ErrorMessage);
        Assert.Empty(vm.People);
    }
}
