using InterlinedList.Core.Links;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;

namespace InterlinedList.E2E.Social;

public sealed class SharingTests
{
    private const string ListId = "l_01JSHARE0000000000000000001";

    private static async Task<(TestApp App, ShareViewModel Vm)> OpenDialogAsync(string type = "lists", string id = ListId)
    {
        var app = await TestApp.StartAsync();
        app.Server.SetShareOwner(type, id, app.Server.Ada, "Groceries");
        await app.SignInAsync(realtime: false);
        var vm = app.Get<ShareViewModel>();
        await vm.LoadAsync(new ShareTarget(type, id, "Groceries"));
        Assert.Null(vm.ErrorMessage);
        return (app, vm);
    }

    /// <summary>Ada shares a link; returns its URL.</summary>
    private static async Task<string> CreateLinkAsync(ShareViewModel vm, string role = "viewer", string? password = null)
    {
        vm.LinkRole = role;
        vm.UsePassword = password is not null;
        vm.LinkPassword = password ?? "";
        await vm.CreateLinkCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        return vm.NewLinkUrl!;
    }

    [Fact]
    public async Task The_share_dialog_loads_access_and_my_role()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;

        Assert.Equal("owner", vm.MyRole);
        Assert.Equal("Owner", vm.MyRoleLabel);
        Assert.True(vm.CanManage);
        Assert.Equal("Private", vm.VisibilityLabel);
        Assert.Empty(vm.Grants);
        Assert.Equal(["viewer", "commenter", "editor", "manager"], vm.InviteRoleOptions.Select(o => o.Value).ToArray());
        Assert.Equal(["viewer", "commenter", "editor"], vm.LinkRoleOptions.Select(o => o.Value).ToArray());
        Assert.False(vm.IsWatching);
    }

    [Fact]
    public async Task The_share_dialog_works_for_every_resource_type()
    {
        foreach (var type in new[] { "documents", "list-folders", "doc-folders" })
        {
            var (app, vm) = await OpenDialogAsync(type, "x_" + type);
            await using var _ = app;
            vm.InviteText = "grace";
            await vm.InviteCommand.ExecuteAsync(null);
            Assert.Single(vm.Grants);
            Assert.Contains(app.State.RequestsTo("POST", $"/v1/{type}/x_{type}/grants"), r => r.Body!.Contains("\"handle\":\"grace\""));
        }
    }

    [Fact]
    public async Task Invite_by_handle_grants_access_and_by_email_sends_an_invitation()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;

        vm.InviteText = "@grace";
        vm.InviteRole = "editor";
        await vm.InviteCommand.ExecuteAsync(null);
        var grant = Assert.Single(vm.Grants);
        Assert.Equal("Grace Hopper", grant.Name);
        Assert.Equal("@grace", grant.Handle);
        Assert.Equal("editor", grant.Role);
        Assert.True(grant.CanEdit);
        Assert.Equal("", vm.InviteText);
        Assert.Contains(app.State.Social().Notifications, n => n.UserId == app.Server.Grace.Id && n.Category == "share.granted");

        vm.InviteText = "friend@example.com";
        vm.InviteRole = "commenter";
        await vm.InviteCommand.ExecuteAsync(null);
        var invite = Assert.Single(vm.Invites);
        Assert.Equal("friend@example.com", invite.Email);
        Assert.Equal("Invitation sent to friend@example.com.", vm.StatusMessage);

        vm.InviteText = "nobody_here";
        await vm.InviteCommand.ExecuteAsync(null);
        Assert.Contains("handle", vm.ErrorMessage);
    }

    [Fact]
    public async Task Changing_a_role_saves_it_and_revoking_removes_access()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        vm.InviteText = "grace";
        await vm.InviteCommand.ExecuteAsync(null);
        var grant = vm.Grants[0];

        await vm.ChangeRoleAsync(grant, "manager");
        Assert.Equal("manager", grant.Role);
        Assert.Equal("manager", app.State.Social().Shares[("lists", ListId)].Grants.Single().Role);

        // Setting the role from the UI (two-way binding) saves too.
        grant.Role = "commenter";
        await TestApp.Eventually(() => app.State.Social().Shares[("lists", ListId)].Grants.Single().Role == "commenter");

        await vm.RevokeGrantCommand.ExecuteAsync(grant);
        Assert.Empty(vm.Grants);
        Assert.Empty(app.State.Social().Shares[("lists", ListId)].Grants);
    }

    [Fact]
    public async Task A_manager_can_give_roles_only_up_to_their_own_and_an_editor_cant_manage()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.SetShareOwner("lists", ListId, app.Server.Ada, "Groceries");
        await app.SignInAsync(realtime: false);
        var owner = app.Get<ShareViewModel>();
        await owner.LoadAsync(new ShareTarget("lists", ListId, "Groceries"));
        owner.InviteText = "grace";
        owner.InviteRole = "editor";
        await owner.InviteCommand.ExecuteAsync(null);

        await app.SignInAsync("grace@example.com", realtime: false);
        var editor = app.Get<ShareViewModel>();
        await editor.LoadAsync(new ShareTarget("lists", ListId, "Groceries"));
        Assert.Equal("editor", editor.MyRole);
        Assert.False(editor.CanManage);
        Assert.Empty(editor.Grants);
        Assert.Equal(["viewer", "commenter", "editor"], editor.InviteRoleOptions.Select(o => o.Value).ToArray());

        editor.InviteRole = "manager";
        editor.InviteText = "ken";
        await editor.InviteCommand.ExecuteAsync(null);
        Assert.Equal("You can give a role up to your own (Editor).", editor.ErrorMessage);
    }

    [Fact]
    public async Task Creating_a_link_with_expiry_and_password_shows_the_token_once()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;

        vm.LinkExpiry = "7d";
        vm.UsePassword = true;
        vm.LinkPassword = "abc";
        await vm.CreateLinkCommand.ExecuteAsync(null);
        Assert.Equal("Use a password of at least 4 characters.", vm.ErrorMessage);
        Assert.Empty(app.State.RequestsTo("POST", $"/v1/lists/{ListId}/links"));

        vm.LinkRole = "commenter";
        var url = await CreateLinkAsync(vm, "commenter", "abcd");
        Assert.StartsWith("https://interlinedlist.com/s/ils_", url);
        Assert.True(vm.HasNewLink);
        var body = Assert.Single(app.State.RequestsTo("POST", $"/v1/lists/{ListId}/links")).Body!;
        Assert.Contains("\"expires_at\":\"7d\"", body);
        Assert.Contains("\"password\":\"abcd\"", body);

        var link = Assert.Single(vm.Links);
        Assert.Null(link.Model.Token);
        Assert.True(link.Model.HasPassword);
        Assert.NotNull(link.Model.ExpiresAt);
        Assert.Contains("password", link.Description);
        Assert.Equal("link", vm.Visibility);

        vm.CopyNewLinkCommand.Execute(null);
        Assert.Equal(url, app.Clipboard.Text);
        vm.DismissNewLinkCommand.Execute(null);
        Assert.False(vm.HasNewLink);

        await vm.ReloadCommand.ExecuteAsync(null);
        Assert.Null(vm.NewLinkUrl);
        Assert.Null(vm.Links[0].Model.Url);
    }

    [Fact]
    public async Task Revoked_links_stop_working()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        var url = await CreateLinkAsync(vm);

        await vm.RevokeLinkCommand.ExecuteAsync(vm.Links[0]);
        Assert.Empty(vm.Links);

        await app.Get<LinkNavigator>().TryOpenAsync(url);
        Assert.Contains(app.Dialogs.Shown, s => s.Contains("doesn't work any more"));
        Assert.NotEqual(Pages.ListDetail, app.Navigation.Current);
    }

    [Fact]
    public async Task Invitations_can_be_revoked()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        vm.InviteText = "friend@example.com";
        await vm.InviteCommand.ExecuteAsync(null);

        await vm.RevokeInviteCommand.ExecuteAsync(vm.Invites[0]);
        Assert.Empty(vm.Invites);
        Assert.Equal("revoked", app.State.Social().Shares[("lists", ListId)].Invites.Single().State);
    }

    [Fact]
    public async Task Watch_toggles_with_a_mode()
    {
        // The Lists fake owns list watching; document folders use the generic sharing fake.
        const string folderId = "f_01JSHARE0000000000000000001";
        var (app, vm) = await OpenDialogAsync("doc-folders", folderId);
        await using var _ = app;

        vm.WatchMode = "immediate";
        await vm.ToggleWatchCommand.ExecuteAsync(null);
        Assert.True(vm.IsWatching);
        Assert.Equal("immediate", app.State.Social().Shares[("doc-folders", folderId)].Watchers[app.Server.Ada.Id]);

        await vm.ToggleWatchCommand.ExecuteAsync(null);
        Assert.False(vm.IsWatching);
        Assert.Empty(app.State.Social().Shares[("doc-folders", folderId)].Watchers);
    }

    [Fact]
    public async Task Opening_a_password_link_asks_for_the_password_then_claims_and_opens_it()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        var url = await CreateLinkAsync(vm, "editor", "s3cret");

        await app.SignInAsync("grace@example.com", realtime: false);
        app.Dialogs.Answer("wrong", "s3cret", true);
        Assert.True(await app.Get<LinkNavigator>().TryOpenAsync(url));

        Assert.Contains(app.Dialogs.Shown, s => s.StartsWith("Password required: This link is protected"));
        Assert.Contains(app.Dialogs.Shown, s => s.Contains("That password isn't right"));
        Assert.Contains(app.Dialogs.Shown, s => s.StartsWith("Groceries:") && s.Contains("Editor"));
        var grant = Assert.Single(app.State.Social().Shares[("lists", ListId)].Grants);
        Assert.Equal(app.Server.Grace.Id, grant.User.Id);
        Assert.Equal("editor", grant.Role);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        Assert.Equal(new AppRoute.ListById(ListId, null), app.Navigation.CurrentParameter);
        var claim = Assert.Single(app.State.RequestsTo("POST", "/v1/shared/"));
        Assert.Equal("s3cret", claim.Headers["X-Share-Password"]);
    }

    [Fact]
    public async Task Opening_a_link_without_adding_it_keeps_the_token_for_reads()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        var url = await CreateLinkAsync(vm);
        var token = url[(url.LastIndexOf('/') + 1)..];

        await app.SignInAsync("grace@example.com", realtime: false);
        app.Dialogs.Answer(false); // "Just open"
        Assert.True(await app.Get<LinkNavigator>().TryOpenAsync(url));

        Assert.Empty(app.State.Social().Shares[("lists", ListId)].Grants);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        var headers = app.Get<ShareTokenStore>().HeadersFor(ListId);
        Assert.Equal(token, headers!["X-Share-Token"]);
    }

    [Fact]
    public async Task Cancelling_the_password_prompt_opens_nothing()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        var url = await CreateLinkAsync(vm, password: "s3cret");

        await app.SignInAsync("grace@example.com", realtime: false);
        app.Dialogs.Answer((object?)null);
        await app.Get<LinkNavigator>().TryOpenAsync(url);
        Assert.Empty(app.State.RequestsTo("POST", "/v1/shared/"));
        Assert.NotEqual(Pages.ListDetail, app.Navigation.Current);
    }

    [Fact]
    public async Task Accepting_an_email_invite_grants_access_and_opens_the_item()
    {
        var (app, vm) = await OpenDialogAsync("documents", "d_01JSHARE0000000000000000001");
        await using var _ = app;
        vm.InviteText = "grace@example.com";
        vm.InviteRole = "commenter";
        await vm.InviteCommand.ExecuteAsync(null);
        var token = app.State.Social().Shares[("documents", "d_01JSHARE0000000000000000001")].Invites.Single().Token;

        await app.SignInAsync("grace@example.com", realtime: false);
        app.Dialogs.Answer(true);
        Assert.True(await app.Get<LinkNavigator>().TryOpenAsync($"https://interlinedlist.com/invites/{token}"));

        Assert.Contains(app.Dialogs.Shown, s => s.StartsWith("Accept invitation: You're invited to Groceries as Commenter."));
        var grant = Assert.Single(app.State.Social().Shares[("documents", "d_01JSHARE0000000000000000001")].Grants);
        Assert.Equal("commenter", grant.Role);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);

        // Opening it again just opens the item.
        Assert.True(await app.Get<SharedLinkViewModel>().OpenInviteAsync(token));
        Assert.Single(app.State.RequestsTo("POST", "/v1/invites/"));
    }

    [Fact]
    public async Task An_invite_for_another_address_explains_and_doesnt_accept()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        vm.InviteText = "someone.else@example.com";
        await vm.InviteCommand.ExecuteAsync(null);
        var token = app.State.Social().Shares[("lists", ListId)].Invites.Single().Token;

        await app.SignInAsync("grace@example.com", realtime: false);
        var opener = app.Get<SharedLinkViewModel>();
        Assert.False(await opener.OpenInviteAsync(token));
        Assert.Contains("different email address", opener.ErrorMessage);
        Assert.Empty(app.State.RequestsTo("POST", "/v1/invites/"));

        // A revoked invite says so.
        await app.SignInAsync(realtime: false);
        await vm.ReloadCommand.ExecuteAsync(null);
        await vm.RevokeInviteCommand.ExecuteAsync(vm.Invites[0]);
        Assert.False(await opener.OpenInviteAsync(token));
        Assert.Equal("This invitation was withdrawn.", opener.ErrorMessage);
    }

    [Fact]
    public async Task Shared_with_me_lists_claimed_links_and_accepted_invites()
    {
        var (app, vm) = await OpenDialogAsync();
        await using var _ = app;
        var url = await CreateLinkAsync(vm);
        app.Server.SetShareOwner("documents", "d_01JSHARE0000000000000000002", app.Server.Ada, "Recipes");
        var docShare = app.Get<ShareViewModel>();
        await docShare.LoadAsync(new ShareTarget("documents", "d_01JSHARE0000000000000000002", "Recipes"));
        docShare.InviteText = "grace";
        await docShare.InviteCommand.ExecuteAsync(null);

        await app.SignInAsync("grace@example.com", realtime: false);
        app.Dialogs.Answer(true);
        await app.Get<LinkNavigator>().TryOpenAsync(url);

        var shared = app.Get<SharedWithMeViewModel>();
        await shared.OnNavigatedToAsync(null);
        Assert.Equal(["Recipes", "Groceries"], shared.Items.Select(i => i.Title).Order().Reverse().ToArray());
        Assert.All(shared.Items, i => Assert.Equal("ada", i.SharedBy?.Handle));

        shared.TypeFilter = "documents";
        await shared.LoadCommand.ExecuteAsync(null);
        Assert.Equal("Recipes", Assert.Single(shared.Items).Title);

        await shared.OpenCommand.ExecuteAsync(shared.Items[0]);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);
    }
}
