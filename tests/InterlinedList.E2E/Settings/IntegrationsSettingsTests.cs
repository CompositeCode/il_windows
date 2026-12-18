using InterlinedList.E2E.Support;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.SettingsTests;

public sealed class IntegrationsSettingsTests
{
    private static string StateFromLauncher(TestApp app)
    {
        var url = app.Launcher.Opened.Last().Query;
        var state = url.Split('&').Select(p => p.TrimStart('?').Split('=')).First(p => p[0] == "state")[1];
        return Uri.UnescapeDataString(state);
    }

    [Fact]
    public async Task Connect_github_finishes_through_the_oauth_callback_link()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();
        Assert.Empty(vm.Accounts);

        await vm.ConnectCommand.ExecuteAsync("github");
        Assert.True(vm.IsLinking);
        Assert.StartsWith("https://github.com/login/oauth/authorize", app.Launcher.Opened.Last().ToString());
        Assert.Contains("\"return_to\":\"interlinedlist://oauth/github\"", app.LastRequest("POST", "/v1/integrations/github/link/start").Body);
        var state = StateFromLauncher(app);

        var handled = await app.Get<LinkNavigator>().TryOpenAsync($"interlinedlist://oauth/github?code=gh-code&state={Uri.EscapeDataString(state)}");

        Assert.True(handled);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLinking);
        var github = Assert.Single(vm.Accounts);
        Assert.Equal("github", github.Platform);
        Assert.Equal("Connected", github.HealthText);
        Assert.StartsWith("Connected GitHub", vm.SavedText);
        Assert.Equal(Pages.Settings, app.Navigation.Current);
        Assert.Equal("integrations", app.Navigation.CurrentParameter);
        var link = app.LastRequest("POST", "/v1/integrations/github/link").Body();
        Assert.Equal("gh-code", link.GetProperty("code").GetString());
        Assert.Equal(state, link.GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_callback_with_the_wrong_state_or_an_error_is_refused()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();
        var links = app.Get<LinkNavigator>();

        await links.TryOpenAsync("interlinedlist://oauth/github?code=x&state=lnk.nobody");
        Assert.Contains("wasn't started from this app", vm.ErrorMessage);

        await vm.ConnectCommand.ExecuteAsync("github");
        await links.TryOpenAsync("interlinedlist://oauth/github?code=x&state=lnk.forged");
        Assert.Contains("doesn't match", vm.ErrorMessage);
        Assert.True(vm.IsLinking); // the real callback can still arrive

        await links.TryOpenAsync("interlinedlist://oauth/github?error=access_denied&state=" + Uri.EscapeDataString(StateFromLauncher(app)));
        Assert.Equal("Connecting GitHub was cancelled.", vm.ErrorMessage);
        Assert.False(vm.IsLinking);
        Assert.Empty(app.Requests("POST", "/v1/integrations/github/link"));
        Assert.Empty(vm.Accounts);
    }

    [Fact]
    public async Task Bluesky_asks_for_a_handle_and_links_in_app_with_iss()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();

        app.Dialogs.Answer("@ada.bsky.social");
        await vm.ConnectCommand.ExecuteAsync("bluesky");
        Assert.Contains("\"handle\":\"ada.bsky.social\"", app.LastRequest("POST", "/v1/integrations/bluesky/link/start").Body);
        Assert.Equal("bsky.social", app.Launcher.Opened.Last().Host);

        await app.Get<LinkNavigator>().TryOpenAsync(
            $"interlinedlist://oauth/bluesky?code=bs&state={Uri.EscapeDataString(StateFromLauncher(app))}&iss=https%3A%2F%2Fbsky.social");

        var account = Assert.Single(vm.Accounts);
        Assert.Equal("bluesky", account.Platform);
        Assert.Equal("ada.bsky.social", account.Handle);
        Assert.Equal("https://bsky.social", app.LastRequest("POST", "/v1/integrations/bluesky/link").Body().GetProperty("iss").GetString());
    }

    [Fact]
    public async Task X_links_as_twitter_and_mastodon_asks_for_the_server()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();
        var links = app.Get<LinkNavigator>();

        await vm.ConnectCommand.ExecuteAsync("twitter");
        await links.TryOpenAsync($"interlinedlist://oauth/twitter?code=x1&state={Uri.EscapeDataString(StateFromLauncher(app))}");
        Assert.Equal("X", Assert.Single(vm.Accounts).PlatformName);

        app.Dialogs.Answer("https://Hachyderm.io/@ada");
        await vm.ConnectCommand.ExecuteAsync("mastodon");
        Assert.Contains("\"instance\":\"hachyderm.io\"", app.LastRequest("POST", "/v1/integrations/mastodon/link/start").Body);
        Assert.Equal("hachyderm.io", app.Launcher.Opened.Last().Host);
        await links.TryOpenAsync($"interlinedlist://oauth/mastodon?code=m1&state={Uri.EscapeDataString(StateFromLauncher(app))}");
        Assert.Equal("ada@hachyderm.io", vm.Accounts.Single(a => a.Platform == "mastodon").Handle);
    }

    [Fact]
    public async Task Accounts_can_be_verified_made_default_labelled_reconnected_and_disconnected()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var store = app.SettingsStore();
        store.SeedIntegration(app.Server.Ada, "mastodon", "ada", isDefault: true, instanceHost: "mastodon.social");
        store.SeedIntegration(app.Server.Ada, "mastodon", "ada_alt", health: "needs_reconnect", instanceHost: "mastodon.social");
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();
        var alt = vm.Accounts.Single(a => a.Handle == "ada_alt@mastodon.social");
        Assert.True(alt.NeedsReconnect);

        await vm.VerifyCommand.ExecuteAsync(vm.Accounts.Single(a => a.Handle == "ada@mastodon.social"));
        Assert.Equal("Checked.", vm.SavedText);

        await vm.MakeDefaultCommand.ExecuteAsync(alt);
        Assert.True(vm.Accounts.Single(a => a.Handle == "ada_alt@mastodon.social").IsDefault);
        Assert.False(vm.Accounts.Single(a => a.Handle == "ada@mastodon.social").IsDefault);

        app.Dialogs.Answer("Work account");
        await vm.RenameCommand.ExecuteAsync(vm.Accounts.Single(a => a.Handle == "ada_alt@mastodon.social"));
        Assert.Equal("Work account", vm.Accounts.Single(a => a.Handle == "ada_alt@mastodon.social").Name);

        // Reconnect runs the link flow again for the same server, without asking.
        await vm.ReconnectCommand.ExecuteAsync(vm.Accounts.Single(a => a.Handle == "ada_alt@mastodon.social"));
        Assert.Contains("\"instance\":\"mastodon.social\"", app.LastRequest("POST", "/v1/integrations/mastodon/link/start").Body);
        vm.CancelLinkingCommand.Execute(null);

        app.Dialogs.Answer(true);
        await vm.DisconnectCommand.ExecuteAsync(vm.Accounts.Single(a => a.Handle == "ada@mastodon.social"));
        Assert.Single(vm.Accounts);
        Assert.Single(app.StateOf(app.Server.Ada).Integrations);
    }

    [Fact]
    public async Task LinkedIn_pages_sync_and_default_targets()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        app.SettingsStore().SeedIntegration(app.Server.Ada, "linkedin", "Ada Lovelace");
        var vm = await app.SectionAsync<IntegrationsSectionViewModel>();
        Assert.True(vm.HasLinkedIn);
        Assert.Single(vm.LinkedInTargets);

        await vm.SyncLinkedInPagesCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.LinkedInTargets.Count);
        var page = vm.LinkedInTargets.Single(t => t.Kind == "Company page");
        Assert.Equal("Acme Corp", page.Name);

        page.IsDefault = true;
        await vm.SaveLinkedInDefaultsCommand.ExecuteAsync(null);
        var body = app.LastRequest("PUT", "/v1/integrations/linkedin/defaults").Body();
        Assert.Equal(page.Id, body.GetProperty("target_ids").EnumerateArray().Single().GetString());
        Assert.True(page.IsDefault);
        Assert.False(vm.LinkedInTargets.Single(t => t.Kind == "Profile").IsDefault);
    }
}
