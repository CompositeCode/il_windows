using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;

namespace InterlinedList.Presentation.AccountSettings;

public enum TwoFactorStep { Idle, Scan, RecoveryCodes }

/// <summary>A sign-in shown on the Sessions list: a SubstratalApps session or an InterlinedList device.</summary>
public sealed record SessionItem(string Id, string Device, string? Location, string? LastUsed, bool IsCurrent, bool CanRevoke)
{
    public string Display => IsCurrent ? Device + " (this device)" : Device;
}

/// <summary>Settings → Account (spec §10.2): email, password, two-factor, sessions, accounts on this device, deletion.</summary>
public sealed partial class AccountSectionViewModel : SettingsSectionViewModel
{
    public const int PasswordMin = 12;
    public const int PasswordMax = 128;

    private readonly AppSession _session;
    private readonly SettingsClient _settings;
    private readonly AuthClient _auth;
    private readonly StepUpService _stepUp;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly IClipboard _clipboard;
    private readonly IFilePicker _files;

    public AccountSectionViewModel(AppSession session, SettingsClient settings, AuthClient auth, StepUpService stepUp,
        IDialogService dialogs, ILauncher launcher, IClipboard clipboard, IFilePicker files, ShellViewModel shell,
        INavigationService navigation) : base(navigation)
    {
        _session = session;
        _settings = settings;
        _auth = auth;
        _stepUp = stepUp;
        _dialogs = dialogs;
        _launcher = launcher;
        _clipboard = clipboard;
        _files = files;
        Shell = shell;
    }

    /// <summary>Accounts on this device: Switch / Add / Sign out are the shell's commands.</summary>
    public ShellViewModel Shell { get; }

    public ObservableCollection<AccountSession> Accounts => Shell.Accounts;

    public ObservableCollection<SessionItem> Sessions { get; } = new();
    public ObservableCollection<SessionItem> Devices { get; } = new();
    public ObservableCollection<string> RecoveryCodes { get; } = new();

    // Email
    [ObservableProperty] private string? _email;
    [ObservableProperty] private string? _pendingEmail;
    [ObservableProperty] private bool _emailVerified;
    [ObservableProperty] private string _newEmail = "";

    // Password
    [ObservableProperty] private string _currentPassword = "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private string _confirmPassword = "";

    // Two-factor
    [ObservableProperty] private bool? _mfaEnabled;
    [ObservableProperty] private TwoFactorStep _twoFactorStep = TwoFactorStep.Idle;
    [ObservableProperty] private string? _otpauthUri;
    [ObservableProperty] private string? _manualKey;
    [ObservableProperty] private string _totpCode = "";
    [ObservableProperty] private string _disableCode = "";

    public string MfaStatusText => MfaEnabled switch
    {
        true => "On — your authenticator app is required when you sign in.",
        false => "Off",
        null => "Unknown",
    };

    public string Standing => _session.Gate.Capabilities is not null ? _session.Gate.Standing : _session.Me?.Standing ?? "active";

    public string StandingText => Standing switch
    {
        "restricted" => "Restricted: you can read, but not post or create anything.",
        "suspended" => "Suspended.",
        "banned" => "Closed.",
        _ => "Good standing.",
    };

    /// <summary>0 (empty) to 4 (strong).</summary>
    public int PasswordStrength => Strength(NewPassword);

    public string PasswordStrengthText => (NewPassword.Length, PasswordStrength) switch
    {
        (0, _) => "",
        (< PasswordMin, _) => $"Use at least {PasswordMin} characters.",
        (_, <= 1) => "Weak",
        (_, 2) => "Fair",
        (_, 3) => "Good",
        _ => "Strong",
    };

    partial void OnNewPasswordChanged(string value)
    {
        OnPropertyChanged(nameof(PasswordStrength));
        OnPropertyChanged(nameof(PasswordStrengthText));
    }

    partial void OnMfaEnabledChanged(bool? value) => OnPropertyChanged(nameof(MfaStatusText));

    public static int Strength(string password)
    {
        if (string.IsNullOrEmpty(password)) return 0;
        var score = 0;
        if (password.Length >= PasswordMin) score++;
        if (password.Length >= 16) score++;
        var classes = new[] { password.Any(char.IsLower), password.Any(char.IsUpper), password.Any(char.IsDigit), password.Any(c => !char.IsLetterOrDigit(c)) }
            .Count(b => b);
        if (classes >= 2) score++;
        if (classes >= 3 || password.Length >= 24) score++;
        if (password.Distinct().Count() < 5) score = Math.Min(score, 1);
        return Math.Min(4, score);
    }

    protected override async Task LoadCoreAsync()
    {
        Shell.ReloadAccounts();
        OnPropertyChanged(nameof(Standing));
        OnPropertyChanged(nameof(StandingText));
        await LoadEmailAsync();
        await LoadSessionsAsync();
    }

    private async Task LoadEmailAsync()
    {
        var state = await _settings.GetEmailAsync();
        ApplyEmail(state);
    }

    private void ApplyEmail(EmailState state)
    {
        Email = state.Email;
        PendingEmail = state.PendingEmail;
        EmailVerified = state.EmailVerified;
        if (state.MfaEnabled is { } mfa) MfaEnabled = mfa;
    }

    private async Task LoadSessionsAsync()
    {
        var list = await _settings.GetSessionsAsync();
        Sessions.Clear();
        foreach (var s in list.Data ?? [])
        {
            Sessions.Add(new SessionItem(s.Id ?? "", DescribeAgent(s.UserAgent), s.IpAddress, s.LastSeenAt ?? s.CreatedAt,
                s.Current == true, s.Current != true));
        }
        Devices.Clear();
        foreach (var d in list.IlDevices)
            Devices.Add(new SessionItem(d.Id, d.DeviceLabel ?? $"InterlinedList ({d.ClientKind})", null, d.CreatedAt, false, false));
    }

    /// <summary>A short device name from a user agent ("Firefox on Linux").</summary>
    public static string DescribeAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return "Unknown device";
        var ua = userAgent;
        if (ua.StartsWith("InterlinedList-Windows", StringComparison.OrdinalIgnoreCase)) return "InterlinedList for Windows";
        string browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("Chrome/") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari" : ua.Split('/')[0];
        string os = ua.Contains("Windows") ? "Windows" : ua.Contains("Mac OS") ? "macOS" : ua.Contains("Android") ? "Android"
            : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" : ua.Contains("Linux") ? "Linux" : "";
        return os.Length > 0 ? $"{browser} on {os}" : browser;
    }

    // ── Email ──

    [RelayCommand]
    private async Task ChangeEmailAsync()
    {
        var email = NewEmail.Trim();
        if (email.Length == 0 || !email.Contains('@') || email.Length > 254)
        {
            ErrorMessage = "Enter a valid email address.";
            return;
        }
        if (await SectionRunAsync(async () =>
            {
                var state = await _settings.ChangeEmailAsync(email);
                ApplyEmail(state);
                NewEmail = "";
            }))
            MarkSaved($"We sent a link to {PendingEmail ?? email}. Your address changes once you click it.");
    }

    [RelayCommand]
    private async Task ResendVerificationAsync()
    {
        if (await SectionRunAsync(() => _auth.ResendVerificationAsync()))
            MarkSaved("Verification email sent.");
    }

    // ── Password ──

    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (CurrentPassword.Length == 0)
        {
            ErrorMessage = "Enter your current password.";
            return;
        }
        if (NewPassword.Length is < PasswordMin or > PasswordMax)
        {
            ErrorMessage = $"Use {PasswordMin} to {PasswordMax} characters for your new password.";
            return;
        }
        if (NewPassword != ConfirmPassword)
        {
            ErrorMessage = "The new passwords don't match.";
            return;
        }
        var ok = await SectionRunAsync(() => _settings.ChangePasswordAsync(CurrentPassword, NewPassword));
        if (ok)
        {
            CurrentPassword = NewPassword = ConfirmPassword = "";
            MarkSaved("Password changed. Your other web and app sessions were signed out.");
        }
        else if (LastError is { } e && e.Is("invalid_credentials"))
        {
            ErrorMessage = "Your current password isn't right.";
        }
    }

    // ── Two-factor ──

    [RelayCommand]
    private async Task StartTwoFactorSetupAsync()
    {
        TotpEnrollment? enrollment = null;
        if (!await SectionRunAsync(async () => enrollment = await _stepUp.RunAsync(() => _settings.StartTotpAsync())) || enrollment is null)
            return;
        OtpauthUri = enrollment.OtpauthUri;
        ManualKey = FormatKey(enrollment.Secret);
        TotpCode = "";
        TwoFactorStep = TwoFactorStep.Scan;
    }

    /// <summary>Groups the base32 secret in fours for typing.</summary>
    public static string? FormatKey(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return secret;
        var sb = new StringBuilder();
        for (var i = 0; i < secret.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(secret[i]);
        }
        return sb.ToString();
    }

    [RelayCommand]
    private async Task ConfirmTwoFactorAsync()
    {
        var code = new string(TotpCode.Where(char.IsDigit).ToArray());
        if (code.Length != 6)
        {
            ErrorMessage = "Enter the 6-digit code from your authenticator app.";
            return;
        }
        TotpConfirmed? confirmed = null;
        var ok = await SectionRunAsync(async () => confirmed = await _stepUp.RunAsync(() => _settings.ConfirmTotpAsync(code)));
        if (!ok || confirmed is null)
        {
            if (LastError is { } e && e.Is("invalid_mfa_code")) ErrorMessage = "That code isn't right. Check your authenticator app's clock and try again.";
            return;
        }
        MfaEnabled = confirmed.MfaEnabled ?? true;
        OtpauthUri = null;
        ManualKey = null;
        TotpCode = "";
        RecoveryCodes.Clear();
        foreach (var c in confirmed.RecoveryCodes ?? []) RecoveryCodes.Add(c);
        TwoFactorStep = RecoveryCodes.Count > 0 ? TwoFactorStep.RecoveryCodes : TwoFactorStep.Idle;
        MarkSaved("Two-factor authentication is on.");
    }

    [RelayCommand]
    private void CancelTwoFactorSetup()
    {
        OtpauthUri = null;
        ManualKey = null;
        TotpCode = "";
        TwoFactorStep = TwoFactorStep.Idle;
    }

    public string RecoveryCodesText =>
        "InterlinedList recovery codes" + Environment.NewLine +
        "Each code works once. Keep them somewhere safe." + Environment.NewLine + Environment.NewLine +
        string.Join(Environment.NewLine, RecoveryCodes);

    [RelayCommand]
    private void CopyRecoveryCodes()
    {
        if (RecoveryCodes.Count == 0) return;
        _clipboard.SetText(RecoveryCodesText);
        StatusMessage = "Recovery codes copied.";
    }

    [RelayCommand]
    private async Task SaveRecoveryCodesAsync()
    {
        if (RecoveryCodes.Count == 0) return;
        var stream = await _files.PickSaveAsync("interlinedlist-recovery-codes.txt", ".txt");
        if (stream is null) return;
        await using (stream)
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            await writer.WriteAsync(RecoveryCodesText);
        StatusMessage = "Recovery codes saved.";
    }

    /// <summary>Hides the recovery codes for good (they're shown only once).</summary>
    [RelayCommand]
    private void DoneWithRecoveryCodes()
    {
        RecoveryCodes.Clear();
        TwoFactorStep = TwoFactorStep.Idle;
    }

    [RelayCommand]
    private async Task DisableTwoFactorAsync()
    {
        var code = DisableCode.Trim();
        if (code.Length == 0)
        {
            ErrorMessage = "Enter a code from your authenticator app or a recovery code.";
            return;
        }
        if (!await _dialogs.ConfirmAsync("Turn off two-factor authentication",
                "Your account will be protected by your password only. Creating API tokens and webhooks needs two-factor.", "Turn off", destructive: true))
            return;
        var isTotp = code.Length == 6 && code.All(char.IsDigit);
        var ok = await SectionRunAsync(() => _settings.DisableTotpAsync(isTotp ? code : null, isTotp ? null : code));
        if (ok)
        {
            MfaEnabled = false;
            DisableCode = "";
            MarkSaved("Two-factor authentication is off.");
        }
        else if (LastError is { } e && e.Is("invalid_mfa_code"))
        {
            ErrorMessage = "That code isn't right.";
        }
    }

    /// <summary>Two-factor status was unknown until an action revealed it (gaps.md G27).</summary>
    public void NoteMfaNotEnabled() => MfaEnabled = false;

    // ── Sessions ──

    [RelayCommand]
    private async Task RevokeSessionAsync(SessionItem? session)
    {
        if (session is null || !session.CanRevoke) return;
        if (!await _dialogs.ConfirmAsync("Sign out session", $"Sign out {session.Device}?", "Sign out")) return;
        if (await SectionRunAsync(async () =>
            {
                await _settings.RevokeSessionAsync(session.Id);
                Sessions.Remove(session);
            }))
            MarkSaved("Signed out.");
    }

    [RelayCommand]
    private async Task RevokeAllOtherSessionsAsync()
    {
        if (!await _dialogs.ConfirmAsync("Sign out all other sessions",
                "Sign out of every other browser and app? This PC stays signed in.", "Sign out others"))
            return;
        RevokedCount? result = null;
        if (await SectionRunAsync(async () =>
            {
                result = await _settings.RevokeAllSessionsAsync(keepCurrent: true);
                await LoadSessionsAsync();
            }))
            MarkSaved(result?.Revoked == 1 ? "Signed out 1 other session." : $"Signed out {result?.Revoked ?? 0} other sessions.");
    }

    // ── Accounts on this device ──

    [RelayCommand]
    private Task SwitchAccountAsync(AccountSession? account) =>
        account is null ? Task.CompletedTask : Shell.SwitchAccountCommand.ExecuteAsync(account);

    [RelayCommand]
    private Task AddAccountAsync() => Shell.AddAccountCommand.ExecuteAsync(null);

    [RelayCommand]
    private Task SignOutAsync() => Shell.SignOutCommand.ExecuteAsync(null);

    // ── Delete account ──

    public const string DeletionExplanation =
        "Deleting your account removes your profile at once. It becomes permanent after 7 days, and your content is purged " +
        "within 30 days. You can cancel during those 7 days. A Standard subscription isn't cancelled by deleting your " +
        "account; cancel it in billing first. Deleting needs a two-factor code.";

    public string DeletionExplanationText => DeletionExplanation;

    [ObservableProperty] private DateTimeOffset? _deletionScheduledFor;

    public bool IsDeletionScheduled => DeletionScheduledFor is not null;

    public string? DeletionText => DeletionScheduledFor is { } at
        ? $"Your account is scheduled for deletion on {at.ToLocalTime().ToString("f", System.Globalization.CultureInfo.CurrentCulture)}. Cancel before then to keep it."
        : null;

    partial void OnDeletionScheduledForChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(IsDeletionScheduled));
        OnPropertyChanged(nameof(DeletionText));
    }

    /// <summary>Explains the consequences, asks for the handle, steps up, then schedules deletion.</summary>
    [RelayCommand]
    private async Task DeleteAccountAsync()
    {
        if (!await _dialogs.ConfirmAsync("Delete account", DeletionExplanation, "Continue", destructive: true)) return;
        var handle = _session.Me?.Handle ?? _session.Account?.Handle ?? "";
        var typed = await _dialogs.PromptAsync("Delete account", $"Type your handle, {handle}, to confirm.", handle);
        if (typed is null) return;
        if (!string.Equals(typed.Trim().TrimStart('@'), handle, StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "The handle you typed doesn't match. Your account wasn't deleted.";
            return;
        }
        ErasureRequest? request = null;
        if (!await SectionRunAsync(async () => request = await _stepUp.RunAsync(() => _settings.RequestDeletionAsync())) || request is null)
            return;
        DeletionScheduledFor = DateTimeOffset.TryParse(request.ScheduledFor, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.UtcNow.AddDays(7);
        MarkSaved("Deletion scheduled.");
    }

    [RelayCommand]
    private async Task CancelDeletionAsync()
    {
        if (await SectionRunAsync(() => _settings.CancelDeletionAsync()))
        {
            DeletionScheduledFor = null;
            MarkSaved("Deletion cancelled. Your account is back.");
        }
    }

    /// <summary>Opens the website's account page (for anything the app can't do).</summary>
    [RelayCommand]
    private Task OpenAccountOnWebAsync() => _launcher.OpenAsync(SettingsLinks.DeleteAccount);
}
