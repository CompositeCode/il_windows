using InterlinedList.E2E.Support;
using InterlinedList.FakeServer;
using InterlinedList.FakeServer.Endpoints.AccountSettings;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.SettingsTests;

public sealed class AccountSettingsTests
{
    [Fact]
    public async Task Email_change_shows_the_pending_address_and_resends_verification()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        Assert.Equal("ada@example.com", vm.Email);
        Assert.True(vm.EmailVerified);
        Assert.False(vm.MfaEnabled);

        vm.NewEmail = "grace@example.com";
        await vm.ChangeEmailCommand.ExecuteAsync(null);
        Assert.Equal("Another account uses that email.", vm.ErrorMessage);

        vm.NewEmail = "ada.lovelace@example.com";
        await vm.ChangeEmailCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("ada.lovelace@example.com", vm.PendingEmail);
        Assert.Equal("ada@example.com", vm.Email);
        Assert.Contains("ada.lovelace@example.com", vm.SavedText);

        await vm.ResendVerificationCommand.ExecuteAsync(null);
        Assert.Single(app.State.RequestsTo("POST", "/v1/auth/email/verify/resend"));
        Assert.Equal("Verification email sent.", vm.SavedText);
    }

    [Fact]
    public async Task Password_change_validates_then_changes_the_password()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();

        vm.CurrentPassword = FakeServerHost.AdaPassword;
        vm.NewPassword = "short";
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Contains("12 to 128", vm.ErrorMessage);
        Assert.Equal("Use at least 12 characters.", vm.PasswordStrengthText);

        vm.NewPassword = "Another long passphrase 42!";
        Assert.True(vm.PasswordStrength >= 3);
        vm.ConfirmPassword = "something else entirely";
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Equal("The new passwords don't match.", vm.ErrorMessage);

        vm.CurrentPassword = "wrong password";
        vm.ConfirmPassword = vm.NewPassword;
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Equal("Your current password isn't right.", vm.ErrorMessage);
        Assert.Single(app.State.RequestsTo("POST", "/v1/me/password")); // only the wrong-password try reached the server

        vm.CurrentPassword = FakeServerHost.AdaPassword;
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Another long passphrase 42!", app.Server.Ada.Password);
        Assert.Equal("", vm.NewPassword);
        Assert.Contains("Password changed", vm.SavedText);
    }

    [Fact]
    public async Task Two_factor_setup_confirm_recovery_codes_and_disable()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        Assert.Equal("Off", vm.MfaStatusText);

        await vm.StartTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.Equal(TwoFactorStep.Scan, vm.TwoFactorStep);
        Assert.StartsWith("otpauth://totp/InterlinedList:", vm.OtpauthUri);
        Assert.Equal("JBSW Y3DP EHPK 3PXP", vm.ManualKey);

        vm.TotpCode = "000000";
        await vm.ConfirmTwoFactorCommand.ExecuteAsync(null);
        Assert.Contains("isn't right", vm.ErrorMessage);

        vm.TotpCode = "123 456";
        await vm.ConfirmTwoFactorCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.MfaEnabled);
        Assert.Equal(TwoFactorStep.RecoveryCodes, vm.TwoFactorStep);
        Assert.Equal(10, vm.RecoveryCodes.Count);
        Assert.Equal(SettingsStore.TotpCode, app.Server.Ada.MfaCode);

        vm.CopyRecoveryCodesCommand.Execute(null);
        Assert.Contains(vm.RecoveryCodes[0], app.Clipboard.Text);
        await vm.SaveRecoveryCodesCommand.ExecuteAsync(null);
        var saved = System.Text.Encoding.UTF8.GetString(app.Files.Saved["interlinedlist-recovery-codes.txt"]);
        Assert.Contains(vm.RecoveryCodes[9], saved);
        var recovery = vm.RecoveryCodes[3];
        vm.DoneWithRecoveryCodesCommand.Execute(null);
        Assert.Empty(vm.RecoveryCodes);
        Assert.Equal(TwoFactorStep.Idle, vm.TwoFactorStep);

        vm.DisableCode = recovery;
        app.Dialogs.Answer(true);
        await vm.DisableTwoFactorCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.MfaEnabled);
        Assert.Null(app.Server.Ada.MfaCode);
        Assert.Contains("\"recovery_code\"", app.LastRequest("POST", "/v1/me/mfa/totp/disable").Body);
    }

    [Fact]
    public async Task Two_factor_status_comes_from_the_email_state()
    {
        await using var app = await SettingsTestSupport.StartSignedInWithMfaAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        Assert.True(vm.MfaEnabled);
        Assert.StartsWith("On", vm.MfaStatusText);
    }

    [Fact]
    public async Task Sessions_list_marks_this_device_and_signs_others_out()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        Assert.Equal(3, vm.Sessions.Count);
        var current = Assert.Single(vm.Sessions, s => s.IsCurrent);
        Assert.False(current.CanRevoke);
        Assert.EndsWith("(this device)", current.Display);
        Assert.Contains(vm.Sessions, s => s.Device == "Firefox on Linux");
        Assert.NotEmpty(vm.Devices);

        app.Dialogs.Answer(true);
        await vm.RevokeSessionCommand.ExecuteAsync(vm.Sessions.First(s => s.Device == "Firefox on Linux"));
        Assert.Equal(2, vm.Sessions.Count);
        Assert.Single(app.State.RequestsTo("DELETE", "/v1/me/sessions/ps_web"));

        app.Dialogs.Answer(true);
        await vm.RevokeAllOtherSessionsCommand.ExecuteAsync(null);
        Assert.Single(vm.Sessions);
        Assert.True(vm.Sessions[0].IsCurrent);
        Assert.Contains("\"keep_current\":true", app.LastRequest("POST", "/v1/me/sessions/revoke-all").Body);
        Assert.Equal("Signed out 1 other session.", vm.SavedText);
    }

    [Fact]
    public async Task Platform_session_required_asks_to_sign_in_again_while_the_app_keeps_working()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        app.SettingsStore().EndPlatformSession(app.Server.Ada);
        var vm = app.Get<AccountSectionViewModel>();
        await vm.LoadAsync(force: true);

        Assert.False(vm.IsLoaded);
        Assert.True(vm.NeedsSignInAgain);
        Assert.Contains("Sign in again", vm.ErrorMessage);
        Assert.NotNull(app.Session.Account); // still signed in; nothing was refreshed or removed
        Assert.Empty(app.State.RequestsTo("POST", "/v1/auth/refresh"));

        // The rest of the app keeps working.
        var profile = await app.SectionAsync<ProfileSectionViewModel>();
        Assert.Equal("ada", profile.Handle);

        vm.SignInAgainCommand.Execute(null);
        Assert.Equal(Pages.SignIn, app.Navigation.Current);
        Assert.False(vm.NeedsSignInAgain);
    }

    [Fact]
    public async Task Delete_account_without_two_factor_explains_it_is_needed()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();

        app.Dialogs.Answer(true, "ada", "123456");
        await vm.DeleteAccountCommand.ExecuteAsync(null);

        Assert.True(app.Shown("permanent after 7 days"));
        Assert.True(app.Shown("Two-factor authentication needed"));
        Assert.False(vm.IsDeletionScheduled);
        Assert.Null(app.StateOf(app.Server.Ada).Deletion);
    }

    [Fact]
    public async Task Delete_account_with_the_wrong_handle_does_nothing()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        app.Dialogs.Answer(true, "grace");
        await vm.DeleteAccountCommand.ExecuteAsync(null);
        Assert.Contains("doesn't match", vm.ErrorMessage);
        Assert.Empty(app.State.RequestsTo("POST", "/v1/me/deletion"));
    }

    [Fact]
    public async Task Delete_account_steps_up_schedules_and_can_be_cancelled()
    {
        await using var app = await SettingsTestSupport.StartSignedInWithMfaAsync();
        var vm = await app.SectionAsync<AccountSectionViewModel>();

        app.Dialogs.Answer(true, "@secure", "123456");
        await vm.DeleteAccountCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.IsDeletionScheduled);
        Assert.InRange((vm.DeletionScheduledFor!.Value - DateTimeOffset.UtcNow).TotalDays, 6.9, 7.1);
        Assert.Contains("scheduled for deletion", vm.DeletionText);
        Assert.Single(app.State.RequestsTo("POST", "/v1/auth/reauthenticate"));
        Assert.Equal(2, app.State.RequestsTo("POST", "/v1/me/deletion").Count());

        await vm.CancelDeletionCommand.ExecuteAsync(null);
        Assert.False(vm.IsDeletionScheduled);
        Assert.Null(app.StateOf(app.Server.Mfa).Deletion);
    }

    [Fact]
    public async Task Accounts_on_this_device_switch_through_the_shell()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        await app.SignInAsync("grace@example.com", realtime: false);
        var vm = await app.SectionAsync<AccountSectionViewModel>();
        Assert.Equal(2, vm.Accounts.Count);

        await vm.SwitchAccountCommand.ExecuteAsync(vm.Accounts.First(a => a.Handle == "ada"));
        await app.Session.StopRealtimeAsync();
        Assert.Equal("ada", app.Session.Me?.Handle);
    }
}
