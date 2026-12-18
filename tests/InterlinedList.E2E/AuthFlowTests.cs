using InterlinedList.Api.Clients;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.Presentation.Auth;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using InterlinedList.Realtime;

namespace InterlinedList.E2E;

public sealed class AuthFlowTests
{
    [Fact]
    public async Task Sign_in_loads_the_session_and_opens_realtime()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();

        Assert.Equal(Pages.Home, app.Navigation.Current);
        Assert.Equal("ada", app.Session.Me?.Handle);
        Assert.True(app.Session.Gate.Can("post_message"));
        Assert.Equal("free", app.Session.Plan?.Plan);
        Assert.Equal(666, app.Session.Limits?.Limits.MessageLength.SoftDefault);
        Assert.Equal(RealtimeState.Connected, app.Session.RealtimeState);
        var login = Assert.Single(app.State.RequestsTo("POST", "/v1/auth/login"));
        Assert.Contains("\"client_kind\":\"windows\"", login.Body);
        Assert.StartsWith("InterlinedList-Windows", login.Headers["User-Agent"]);
    }

    [Fact]
    public async Task Wrong_password_shows_the_servers_message()
    {
        await using var app = await TestApp.StartAsync();
        var vm = app.Get<SignInViewModel>();
        vm.Email = "ada@example.com";
        vm.Password = "nope nope nope";
        await vm.SignInCommand.ExecuteAsync(null);

        Assert.Equal("That email and password don't match.", vm.ErrorMessage);
        Assert.Equal(SignInStep.Credentials, vm.Step);
        Assert.Null(app.Session.Account);
    }

    [Fact]
    public async Task Two_factor_sign_in_asks_for_a_code()
    {
        await using var app = await TestApp.StartAsync();
        var vm = app.Get<SignInViewModel>();
        vm.Email = "mfa@example.com";
        vm.Password = FakeServerHost.AdaPassword;
        await vm.SignInCommand.ExecuteAsync(null);
        Assert.Equal(SignInStep.TwoFactor, vm.Step);

        vm.Code = "000000";
        await vm.VerifyCodeCommand.ExecuteAsync(null);
        Assert.Equal("That code isn't right.", vm.ErrorMessage);

        vm.Code = "123456";
        await vm.VerifyCodeCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(Pages.Home, app.Navigation.Current);
        Assert.Equal("secure", app.Session.Me?.Handle);
    }

    [Fact]
    public async Task Sign_up_then_claim_a_handle()
    {
        await using var app = await TestApp.StartAsync();
        var vm = app.Get<SignInViewModel>();
        vm.ShowSignUpCommand.Execute(null);
        vm.Email = "new@example.com";
        vm.Password = "short";
        vm.DisplayName = "New Person";
        await vm.SignUpCommand.ExecuteAsync(null);
        Assert.Contains("12", vm.ErrorMessage);

        vm.Password = "a long enough password";
        await vm.SignUpCommand.ExecuteAsync(null);
        Assert.Equal(SignInStep.ChooseHandle, vm.Step);

        vm.Handle = "ada";
        await TestApp.Eventually(() => vm.HandleStatus is not null);
        Assert.False(vm.HandleAvailable);

        vm.Handle = "newperson";
        await TestApp.Eventually(() => vm.HandleAvailable);
        await vm.ClaimHandleCommand.ExecuteAsync(null);
        Assert.Equal(Pages.Home, app.Navigation.Current);
        Assert.Equal("newperson", app.Session.Me?.Handle);
        Assert.Contains("Verify your email", app.Get<ShellViewModel>().BannerMessage);
    }

    [Fact]
    public async Task Expired_access_token_is_refreshed_once_and_the_request_retried()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var before = app.Session.Account!;
        app.State.ExpireAccessTokens(app.Server.Ada);

        // Several calls at once must share one refresh.
        var account = app.Get<AccountClient>();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => account.GetMeAsync()));

        Assert.Single(app.State.RequestsTo("POST", "/v1/auth/refresh"));
        Assert.NotEqual(before.AccessToken, app.Session.Account!.AccessToken);
        Assert.NotEqual(before.RefreshToken, app.Session.Account!.RefreshToken);
    }

    [Fact]
    public async Task A_failed_refresh_signs_out_to_the_sign_in_page()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var shell = app.Get<ShellViewModel>();
        lock (app.State.Gate) foreach (var t in app.State.Tokens) { t.Revoked = true; }

        await app.Session.RefreshAsync().ContinueWith(_ => { });

        await TestApp.Eventually(() => app.Navigation.Current == Pages.SignIn);
        Assert.Null(app.Session.Account);
        Assert.Equal("Please sign in again.", shell.StatusMessage);
    }

    [Fact]
    public async Task Sign_out_revokes_the_device_token()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var shell = app.Get<ShellViewModel>();
        app.Dialogs.Answer(true);
        await shell.SignOutCommand.ExecuteAsync(null);

        Assert.Single(app.State.RequestsTo("POST", "/v1/auth/logout"));
        Assert.Null(app.Session.Account);
        Assert.Equal(Pages.SignIn, app.Navigation.Current);
        Assert.Equal(RealtimeState.Stopped, app.Session.RealtimeState);
    }

    [Fact]
    public async Task Several_accounts_can_be_signed_in_and_switched()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        await app.SignInAsync("grace@example.com", realtime: false);
        var shell = app.Get<ShellViewModel>();
        shell.ReloadAccounts();
        Assert.Equal(2, shell.Accounts.Count);
        Assert.Equal("grace", app.Session.Me?.Handle);

        await shell.SwitchAccountCommand.ExecuteAsync(shell.Accounts.First(a => a.Handle == "ada"));
        Assert.Equal("ada", app.Session.Me?.Handle);
    }

    [Fact]
    public async Task Session_revoked_over_realtime_signs_the_device_out()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        app.Server.Realtime.PublishToUser(app.Server.Ada, "session.revoked", new { reason = "signed_out", scope = "devices" });

        await TestApp.Eventually(() => app.Navigation.Current == Pages.SignIn);
        Assert.Null(app.Session.Account);
    }

    [Fact]
    public async Task Realtime_reconnects_and_asks_for_catch_up_after_a_drop()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var catchUps = 0;
        app.Session.CatchUp += (_, _) => catchUps++;

        app.Server.Realtime.DropAll();
        await TestApp.Eventually(() => catchUps >= 1, TimeSpan.FromSeconds(10), "catch-up after reconnect");
        Assert.Equal(RealtimeState.Connected, app.Session.RealtimeState);
    }

    [Fact]
    public async Task Pasted_links_open_in_app()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var shell = app.Get<ShellViewModel>();

        shell.SearchText = "https://interlinedlist.com/@grace/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0";
        await shell.SubmitSearchCommand.ExecuteAsync(null);
        Assert.Equal(Pages.Thread, app.Navigation.Current);
        Assert.Equal("m_01JABCDEFGHJKMNPQRSTVWXYZ0", app.Navigation.CurrentParameter);

        shell.SearchText = "music";
        await shell.SubmitSearchCommand.ExecuteAsync(null);
        Assert.Equal(Pages.Search, app.Navigation.Current);
    }
}
