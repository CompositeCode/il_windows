using System.Text.Json;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Sign-in, two-factor, sign-up, sign-out and step-up (Building a native app guide).</summary>
public sealed class AuthClient(ApiClient api)
{
    private static readonly RequestOptions Anonymous = new() { Anonymous = true };

    public async Task<LoginOutcome> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        var json = await api.PostAsync<JsonElement>("/v1/auth/login", new
        {
            email,
            password,
            client_kind = api.Options.ClientKind,
            device_label = api.Options.DeviceLabel,
        }, Anonymous, ct);
        return Complete(LoginOutcome.Parse(json));
    }

    public async Task<LoginOutcome> VerifyMfaAsync(string ticket, string? code, string? recoveryCode, CancellationToken ct = default)
    {
        var json = await api.PostAsync<JsonElement>("/v1/auth/mfa/verify", new
        {
            mfa_ticket = ticket,
            code = string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            recovery_code = string.IsNullOrWhiteSpace(recoveryCode) ? null : recoveryCode.Trim(),
            client_kind = api.Options.ClientKind,
        }, Anonymous, ct);
        return Complete(LoginOutcome.Parse(json));
    }

    public async Task<LoginOutcome> SignUpAsync(string email, string password, string displayName, CancellationToken ct = default)
    {
        var json = await api.PostAsync<JsonElement>("/v1/auth/signup", new
        {
            email,
            password,
            display_name = displayName,
            client_kind = api.Options.ClientKind,
            device_label = api.Options.DeviceLabel,
        }, Anonymous, ct);
        return Complete(LoginOutcome.Parse(json));
    }

    /// <summary>Signs out this device (or every native device) and forgets the account locally.</summary>
    public async Task LogoutAsync(bool allSessions = false, CancellationToken ct = default)
    {
        var session = api.Sessions.Active;
        if (session is null) return;
        try
        {
            await api.SendAsync<JsonElement>(HttpMethod.Post, "/v1/auth/logout", new { all_sessions = allSessions }, null, ct);
        }
        catch (Core.Errors.ApiException)
        {
            // Already signed out on the server, or offline: forget the tokens anyway.
        }
        api.Sessions.Remove(session.AccountId);
    }

    public Task<AccessState> GetAccessAsync(CancellationToken ct = default) =>
        api.GetAsync<AccessState>("/v1/auth/access", null, ct);

    public Task ForgotPasswordAsync(string email, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/auth/password/forgot", new { email }, Anonymous, ct);

    public Task ResetPasswordAsync(string token, string password, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/auth/password/reset", new { token, password }, Anonymous, ct);

    public Task VerifyEmailAsync(string token, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/auth/email/verify", new { token }, null, ct);

    public Task ResendVerificationAsync(CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/auth/email/verify/resend", new { }, null, ct);

    /// <summary>Step-up with a two-factor or recovery code; opens a 10-minute window.</summary>
    public Task<Reauthentication> ReauthenticateAsync(string? code, string? recoveryCode, CancellationToken ct = default) =>
        api.PostAsync<Reauthentication>("/v1/auth/reauthenticate", new
        {
            code = string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            recovery_code = string.IsNullOrWhiteSpace(recoveryCode) ? null : recoveryCode.Trim(),
        }, null, ct);

    private LoginOutcome Complete(LoginOutcome outcome)
    {
        if (outcome is LoginOutcome.SignedIn signedIn)
        {
            var r = signedIn.Result;
            var expires = DateTimeOffset.TryParse(r.ExpiresAt, out var e) ? e : DateTimeOffset.UtcNow.AddDays(30);
            api.Sessions.Save(new AccountSession(r.Me.Id, r.Me.Handle ?? "", r.Me.DisplayName ?? "", r.Token, r.RefreshToken, expires, DateTimeOffset.UtcNow));
        }
        return outcome;
    }
}
