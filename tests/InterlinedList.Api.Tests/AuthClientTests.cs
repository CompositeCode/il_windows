using System.Net;
using System.Text.Json;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Tests;

public sealed class AuthClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string SignedIn = """
        {"token":"ilt_ada","refresh_token":"ilr_ada","token_type":"Bearer","expires_at":"2026-05-01T00:00:00Z","access":"full",
         "needs_handle":false,"me":{"id":"u_ada","handle":"ada","display_name":"Ada Lovelace"}}
        """;

    [Fact]
    public async Task Login_saves_and_activates_the_session()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, SignedIn));
        h.SignIn("u_other", access: "ilt_other");
        var auth = new AuthClient(h.Api);

        var outcome = await auth.LoginAsync("ada@example.com", "secret", Ct);

        Assert.IsType<LoginOutcome.SignedIn>(outcome);
        var active = h.Sessions.Active!;
        Assert.Equal(("u_ada", "ada", "Ada Lovelace"), (active.AccountId, active.Handle, active.DisplayName));
        Assert.Equal(("ilt_ada", "ilr_ada"), (active.AccessToken, active.RefreshToken));
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), active.ExpiresAt);

        var request = Assert.Single(h.Handler.Requests);
        Assert.Equal("/v1/auth/login", request.Path);
        Assert.Null(request.Header("Authorization"));
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("ada@example.com", body.RootElement.GetProperty("email").GetString());
        Assert.Equal("secret", body.RootElement.GetProperty("password").GetString());
        Assert.Equal("windows", body.RootElement.GetProperty("client_kind").GetString());
        Assert.Equal("Test PC", body.RootElement.GetProperty("device_label").GetString());
    }

    [Fact]
    public async Task Login_returns_the_two_factor_challenge_without_saving()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, """{"mfa_required":true,"mfa_ticket":"mt_1","methods":["totp","recovery_code"],"expires_in":300}"""));
        var auth = new AuthClient(h.Api);

        var outcome = await auth.LoginAsync("mfa@example.com", "secret", Ct);

        var challenge = Assert.IsType<LoginOutcome.TwoFactorRequired>(outcome).Challenge;
        Assert.Equal("mt_1", challenge.MfaTicket);
        Assert.Equal(["totp", "recovery_code"], challenge.Methods);
        Assert.Null(h.Sessions.Active);
    }

    [Fact]
    public async Task Verifying_the_code_saves_the_session_and_trims_input()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, SignedIn));
        var auth = new AuthClient(h.Api);

        await auth.VerifyMfaAsync("mt_1", " 123456 ", "  ", Ct);

        Assert.Equal("u_ada", h.Sessions.Active!.AccountId);
        Assert.Equal("""{"mfa_ticket":"mt_1","code":"123456","client_kind":"windows"}""", h.Handler.Requests.Single().Body);
    }

    [Fact]
    public async Task No_access_signs_nobody_in()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK,
            """{"access":"none","reason":"removed","help_url":"https://x","platform_session":{"access_token":"a","refresh_token":"b","expires_in":60}}"""));
        var auth = new AuthClient(h.Api);

        var outcome = await auth.SignUpAsync("new@example.com", "long password", "New", Ct);

        Assert.IsType<LoginOutcome.NoAccess>(outcome);
        Assert.Null(h.Sessions.Active);
        Assert.Contains("\"display_name\":\"New\"", h.Handler.Requests.Single().Body);
    }

    [Fact]
    public async Task Wrong_password_surfaces_the_servers_message()
    {
        var h = new Harness(_ => FakeHandler.Error(HttpStatusCode.Unauthorized, "invalid_credentials", "That email and password don't match."));
        var auth = new AuthClient(h.Api);

        var e = await Assert.ThrowsAsync<ApiException>(() => auth.LoginAsync("ada@example.com", "nope", Ct));

        Assert.Equal("That email and password don't match.", e.Message);
        Assert.Null(h.Sessions.Active);
        Assert.Empty(h.Ended);
    }

    [Fact]
    public async Task Logout_forgets_the_account_even_when_offline()
    {
        var h = new Harness((_, _) => throw new HttpRequestException("offline"));
        h.SignIn("u_ada");
        var auth = new AuthClient(h.Api);

        await auth.LogoutAsync(allSessions: true, Ct);

        Assert.Null(h.Sessions.Get("u_ada"));
        var request = Assert.Single(h.Handler.Requests);
        Assert.Equal("/v1/auth/logout", request.Path);
        Assert.Equal("ilt_old", request.Bearer);
        Assert.Equal("{\"all_sessions\":true}", request.Body);
    }

    [Fact]
    public async Task Logout_without_a_session_does_nothing()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, "{}"));
        await new AuthClient(h.Api).LogoutAsync(ct: Ct);
        Assert.Empty(h.Handler.Requests);
    }
}
