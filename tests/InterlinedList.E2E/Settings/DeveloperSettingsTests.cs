using InterlinedList.E2E.Support;
using InterlinedList.Presentation.AccountSettings;

namespace InterlinedList.E2E.SettingsTests;

public sealed class DeveloperSettingsTests
{
    [Fact]
    public async Task Creating_a_token_without_two_factor_explains_it_is_needed()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<DeveloperSectionViewModel>();
        vm.NewTokenName = "CLI";
        vm.ApplySyncPresetCommand.Execute(null);

        app.Dialogs.Answer("123456");
        await vm.CreateTokenCommand.ExecuteAsync(null);

        Assert.Null(vm.CreatedToken);
        Assert.True(app.Shown("Two-factor authentication needed"));
        Assert.Empty(vm.Tokens);
        Assert.Contains("two-factor", DeveloperSectionViewModel.TwoFactorNote);
    }

    [Fact]
    public async Task Token_create_steps_up_shows_the_token_once_and_revokes()
    {
        await using var app = await SettingsTestSupport.StartSignedInWithMfaAsync();
        var vm = await app.SectionAsync<DeveloperSectionViewModel>();

        await vm.CreateTokenCommand.ExecuteAsync(null);
        Assert.Contains("name", vm.ErrorMessage);
        vm.NewTokenName = "My sync app";
        await vm.CreateTokenCommand.ExecuteAsync(null);
        Assert.Contains("scope", vm.ErrorMessage);

        vm.ApplySyncPresetCommand.Execute(null);
        Assert.Equal(["documents:read", "documents:write"], vm.Scopes.Where(s => s.IsSelected).Select(s => s.Value).ToArray());
        vm.NewTokenExpiryDays = 30;
        app.Dialogs.Answer("123456");
        await vm.CreateTokenCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.StartsWith("ilp_", vm.CreatedToken);
        Assert.Single(app.State.RequestsTo("POST", "/v1/auth/reauthenticate"));
        var body = app.LastRequest("POST", "/v1/me/tokens").Body();
        Assert.Equal(30, body.GetProperty("expires_in_days").GetInt32());
        Assert.Equal(2, body.GetProperty("scopes").GetArrayLength());
        var token = Assert.Single(vm.Tokens);
        Assert.Equal("My sync app", token.Name);
        Assert.Equal("documents:read, documents:write", token.Scopes);
        Assert.Contains("Never used", token.Detail);

        vm.CopyCreatedTokenCommand.Execute(null);
        Assert.Equal(vm.CreatedToken, app.Clipboard.Text);
        vm.DismissCreatedTokenCommand.Execute(null);
        Assert.Null(vm.CreatedToken);

        app.Dialogs.Answer(true);
        await vm.RevokeTokenCommand.ExecuteAsync(vm.Tokens[0]);
        Assert.True(vm.Tokens[0].IsRevoked);
        Assert.False(vm.Tokens[0].CanRevoke);
        Assert.Equal(0, vm.ActiveTokenCount);
    }

    [Fact]
    public async Task Webhooks_create_with_step_up_then_test_rotate_redeliver_edit_pause_and_delete()
    {
        await using var app = await SettingsTestSupport.StartSignedInWithMfaAsync();
        var vm = await app.SectionAsync<DeveloperSectionViewModel>();
        Assert.Equal(14, vm.WebhookEvents.Count);

        vm.NewWebhookUrl = "http://example.com/hook";
        vm.WebhookEvents.First(e => e.Value == "message.created").IsSelected = true;
        await vm.CreateWebhookCommand.ExecuteAsync(null);
        Assert.Contains("https://", vm.ErrorMessage);

        vm.NewWebhookUrl = "https://example.com/hook";
        app.Dialogs.Answer("123456");
        await vm.CreateWebhookCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.StartsWith("whsec_", vm.ShownSecret);
        var created = vm.ShownSecret;
        var hook = Assert.Single(vm.Webhooks);
        Assert.Equal("Active", hook.StatusText);

        vm.DismissSecretCommand.Execute(null);
        vm.SelectedWebhook = hook;
        Assert.Equal("https://example.com/hook", vm.EditWebhookUrl);

        await vm.SendTestCommand.ExecuteAsync(null);
        var delivery = Assert.Single(vm.Deliveries);
        Assert.True(delivery.Succeeded);
        await vm.RedeliverCommand.ExecuteAsync(delivery);
        Assert.Equal(2, vm.Deliveries.Count);
        Assert.Equal(2, vm.Deliveries[0].Delivery.Attempt);

        app.Dialogs.Answer(true);
        await vm.RotateSecretCommand.ExecuteAsync(null);
        Assert.StartsWith("whsec_", vm.ShownSecret);
        Assert.NotEqual(created, vm.ShownSecret);
        vm.CopySecretCommand.Execute(null);
        Assert.Equal(vm.ShownSecret, app.Clipboard.Text);

        vm.EditWebhookUrl = "https://example.com/hook2";
        vm.EditWebhookEvents.First(e => e.Value == "export.ready").IsSelected = true;
        await vm.SaveWebhookCommand.ExecuteAsync(null);
        Assert.Equal("https://example.com/hook2", vm.Webhooks[0].Url);
        Assert.Contains("export.ready", vm.Webhooks[0].Events);

        await vm.ToggleWebhookPausedCommand.ExecuteAsync(vm.Webhooks[0]);
        Assert.True(vm.Webhooks[0].IsPaused);
        await vm.ToggleWebhookPausedCommand.ExecuteAsync(vm.Webhooks[0]);
        Assert.Equal("active", vm.Webhooks[0].Status);

        app.Dialogs.Answer(true);
        await vm.DeleteWebhookCommand.ExecuteAsync(vm.Webhooks[0]);
        Assert.Empty(vm.Webhooks);
        Assert.Null(vm.SelectedWebhook);
    }

    [Fact]
    public async Task Usage_groups_by_token_or_route()
    {
        await using var app = await SettingsTestSupport.StartSignedInWithMfaAsync();
        var vm = await app.SectionAsync<DeveloperSectionViewModel>();
        Assert.Empty(vm.UsageRows); // no tokens yet
        Assert.Contains("Only personal access tokens are counted", vm.UsageSummary);

        vm.UsageGroupBy = "route";
        await TestApp.Eventually(() => vm.UsageRows.Count == 2);
        Assert.Equal("GET /v1/documents", vm.UsageRows[0].Label);
        Assert.Equal(30, vm.UsageRows[0].Requests);
        Assert.Contains("group_by=route", app.State.RequestsTo("GET", "/v1/me/usage").Last().Query);
    }
}
