using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Auth;

public enum SignInStep { Credentials, TwoFactor, SignUp, ChooseHandle, ForgotPassword, NoAccess }

/// <summary>Sign in, two-factor, sign up and handle claim (spec §5.2).</summary>
public sealed partial class SignInViewModel(
    AuthClient auth,
    AccountClient account,
    AppSession session,
    INavigationService navigation,
    ILauncher launcher) : ViewModelBase
{
    private MfaChallenge? _challenge;

    [ObservableProperty] private SignInStep _step = SignInStep.Credentials;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SignInCommand))] private string _email = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SignInCommand))] private string _password = "";
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private bool _useRecoveryCode;
    [ObservableProperty] private string _handle = "";
    [ObservableProperty] private string? _handleStatus;
    [ObservableProperty] private bool _handleAvailable;
    [ObservableProperty] private string? _noAccessUrl;
    [ObservableProperty] private string? _noAccessReason;

    public static int PasswordMin => 12;
    public static int PasswordMax => 128;

    private bool CanSignIn() => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password);

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private Task SignInAsync() => RunAsync(async () =>
    {
        var outcome = await auth.LoginAsync(Email.Trim(), Password);
        await HandleOutcomeAsync(outcome);
    });

    [RelayCommand]
    private Task VerifyCodeAsync() => RunAsync(async () =>
    {
        if (_challenge is null) { Step = SignInStep.Credentials; return; }
        var outcome = await auth.VerifyMfaAsync(_challenge.MfaTicket,
            UseRecoveryCode ? null : Code, UseRecoveryCode ? Code : null);
        await HandleOutcomeAsync(outcome);
    });

    [RelayCommand]
    private void ShowSignUp() { ErrorMessage = null; Step = SignInStep.SignUp; }

    [RelayCommand]
    private void ShowSignIn() { ErrorMessage = null; Step = SignInStep.Credentials; }

    [RelayCommand]
    private void ShowForgotPassword() { ErrorMessage = null; Step = SignInStep.ForgotPassword; }

    [RelayCommand]
    private Task SignUpAsync() => RunAsync(async () =>
    {
        if (Password.Length is < 12 or > 128)
        {
            ErrorMessage = $"Use a password of {PasswordMin}–{PasswordMax} characters.";
            return;
        }
        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            ErrorMessage = "Enter a display name.";
            return;
        }
        var outcome = await auth.SignUpAsync(Email.Trim(), Password, DisplayName.Trim());
        await HandleOutcomeAsync(outcome, isNewAccount: true);
    });

    [RelayCommand]
    private Task SendResetAsync() => RunAsync(async () =>
    {
        await auth.ForgotPasswordAsync(Email.Trim());
        StatusMessage = "If an account exists for that email, a reset link is on its way.";
        Step = SignInStep.Credentials;
    });

    partial void OnHandleChanged(string value)
    {
        HandleAvailable = false;
        HandleStatus = null;
        _ = CheckHandleAsync(value);
    }

    private async Task CheckHandleAsync(string value)
    {
        var handle = value.Trim().TrimStart('@');
        if (!System.Text.RegularExpressions.Regex.IsMatch(handle, "^[A-Za-z0-9_]{3,30}$"))
        {
            HandleStatus = "3–30 letters, numbers or underscores.";
            return;
        }
        try
        {
            var result = await account.CheckHandleAsync(handle);
            if (Handle.Trim().TrimStart('@') != handle) return;
            HandleAvailable = result.Available;
            HandleStatus = result.Available ? "Available" : (result.Reason ?? "Taken");
        }
        catch (Core.Errors.ApiException e)
        {
            HandleStatus = ErrorPresenter.Describe(e);
        }
    }

    [RelayCommand]
    private Task ClaimHandleAsync() => RunAsync(async () =>
    {
        await account.ChangeHandleAsync(Handle.Trim().TrimStart('@'));
        await FinishAsync();
    });

    [RelayCommand]
    private Task OpenHelpAsync() =>
        NoAccessUrl is null ? Task.CompletedTask : launcher.OpenAsync(new Uri(NoAccessUrl));

    private async Task HandleOutcomeAsync(LoginOutcome outcome, bool isNewAccount = false)
    {
        switch (outcome)
        {
            case LoginOutcome.TwoFactorRequired mfa:
                _challenge = mfa.Challenge;
                Code = "";
                Step = SignInStep.TwoFactor;
                break;
            case LoginOutcome.NoAccess none:
                NoAccessReason = none.Access.Reason;
                NoAccessUrl = none.Access.HelpUrl;
                Step = SignInStep.NoAccess;
                break;
            case LoginOutcome.SignedIn signedIn:
                Password = "";
                if (signedIn.Result.NeedsHandle)
                {
                    Step = SignInStep.ChooseHandle;
                    if (isNewAccount) StatusMessage = "We sent you a verification email.";
                    return;
                }
                await FinishAsync();
                break;
        }
    }

    private async Task FinishAsync()
    {
        await session.StartAsync();
        Step = SignInStep.Credentials;
        navigation.NavigateTo(Pages.Home);
    }
}
