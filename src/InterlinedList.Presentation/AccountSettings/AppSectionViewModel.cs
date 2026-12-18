using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>Settings → App (client-only, spec §10.10, §15.3).</summary>
public sealed partial class AppSectionViewModel : SettingsSectionViewModel
{
    private readonly AppSession _session;
    private readonly AuthClient _auth;
    private readonly IAppMaintenance _maintenance;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly INavigationService _navigation;
    private readonly ShellViewModel _shell;
    private readonly NotificationMatrixStore _matrix;

    public AppSectionViewModel(AppSession session, AuthClient auth, IAppMaintenance maintenance, IDialogService dialogs, ILauncher launcher,
        INavigationService navigation, ShellViewModel shell, NotificationMatrixStore matrix) : base(navigation)
    {
        _session = session;
        _auth = auth;
        _maintenance = maintenance;
        _dialogs = dialogs;
        _launcher = launcher;
        _navigation = navigation;
        _shell = shell;
        _matrix = matrix;
    }

    public string Version => _maintenance.Version;

    public string LogsFolder => _maintenance.LogsFolder;

    public string AboutText =>
        $"InterlinedList for Windows {Version}\nMade by CompositeCode. Built with the Windows App SDK (WinUI 3), .NET, " +
        "CommunityToolkit.Mvvm, Markdig, Serilog and QRCoder, each under its own open-source licence (MIT, BSD or Apache 2.0).";

    protected override Task LoadCoreAsync() => Task.CompletedTask;

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (!await _dialogs.ConfirmAsync("Clear local cache",
                "Remove cached messages, lists, documents and images from this PC? You stay signed in; everything is downloaded again as needed.",
                "Clear cache"))
            return;
        await _maintenance.ClearLocalCacheAsync();
        MarkSaved("Local cache cleared.");
    }

    [RelayCommand]
    private Task OpenLogsFolderAsync() => _maintenance.OpenLogsFolderAsync();

    [RelayCommand]
    private Task OpenHelpAsync() => _launcher.OpenAsync(SettingsLinks.Help);

    /// <summary>Signs every account on this PC out and removes the app's local data (before uninstalling).</summary>
    [RelayCommand]
    private async Task SignOutAllAndRemoveDataAsync()
    {
        if (!await _dialogs.ConfirmAsync("Sign out and remove local data",
                "Sign out of every account on this PC and remove InterlinedList's cache, logs and settings from this PC? Your accounts and content stay on InterlinedList.",
                "Sign out and remove", destructive: true))
            return;
        IsBusy = true;
        try
        {
            await _session.StopRealtimeAsync();
            foreach (var account in _session.Sessions.Accounts.ToList())
            {
                _session.Sessions.Activate(account.AccountId);
                await _auth.LogoutAsync(); // forgets the tokens even when offline
            }
            _session.Clear();
            _matrix.Clear();
            await _maintenance.RemoveAllLocalDataAsync();
            _shell.ReloadAccounts();
        }
        finally
        {
            IsBusy = false;
        }
        _navigation.NavigateTo(Pages.SignIn);
    }
}
