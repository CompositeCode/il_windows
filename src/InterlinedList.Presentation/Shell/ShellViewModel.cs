using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Links;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;
using InterlinedList.Realtime;

namespace InterlinedList.Presentation.Shell;

public sealed record NavItem(string Page, string Label, string Glyph, string? BadgeKey = null);

/// <summary>Main window: navigation, account switching, standing banner, link routing (spec §4).</summary>
public sealed partial class ShellViewModel : ViewModelBase
{
    private readonly AppSession _session;
    private readonly AuthClient _auth;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly LinkNavigator _links;

    public ShellViewModel(AppSession session, AuthClient auth, INavigationService navigation, IDialogService dialogs,
        ILauncher launcher, Badges badges, LinkNavigator links, IEnumerable<IAppStartup>? startups = null)
    {
        _session = session;
        _auth = auth;
        _navigation = navigation;
        _dialogs = dialogs;
        _launcher = launcher;
        _links = links;
        Badges = badges;
        _session.SessionEnded += OnSessionEnded;
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSession.Gate) or nameof(AppSession.Me) or nameof(AppSession.Plan))
                RefreshBanner();
            if (e.PropertyName == nameof(AppSession.RealtimeState))
                OnPropertyChanged(nameof(IsOffline));
        };
        _navigation.Navigated += (_, e) => SelectedPage = e.Page;
        Accounts = new ObservableCollection<AccountSession>(session.Sessions.Accounts);
        RefreshBanner();
        foreach (var startup in startups ?? []) startup.Start();
    }

    public Badges Badges { get; }

    public AppSession Session => _session;

    public IReadOnlyList<NavItem> MainItems { get; } =
    [
        new(Pages.Home, "Home", "", nameof(Services.Badges.NewTimelineMessages)),
        new(Pages.Compose, "Compose", ""),
        new(Pages.Drafts, "Drafts", "", nameof(Services.Badges.Drafts)),
        new(Pages.Scheduled, "Scheduled", "", nameof(Services.Badges.Scheduled)),
        new(Pages.Bookmarks, "Bookmarks", ""),
        new(Pages.Documents, "Documents", ""),
        new(Pages.Lists, "Lists", ""),
        new(Pages.Blog, "Blog", ""),
        new(Pages.Notifications, "Notifications", "", nameof(Services.Badges.UnreadNotifications)),
        new(Pages.Search, "Search", ""),
    ];

    public IReadOnlyList<NavItem> FooterItems { get; } =
    [
        new(Pages.Profile, "Profile", "", nameof(Services.Badges.FollowRequests)),
        new(Pages.Settings, "Settings", ""),
    ];

    public ObservableCollection<AccountSession> Accounts { get; }

    [ObservableProperty] private string? _selectedPage;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanner))]
    private string? _bannerMessage;

    public bool HasBanner => !string.IsNullOrEmpty(BannerMessage);
    [ObservableProperty] private bool _isReadOnly;
    [ObservableProperty] private string _searchText = "";

    public bool IsOffline => _session.RealtimeState is RealtimeState.Reconnecting;

    public string PlanLabel => _session.Plan?.Plan == "standard" ? "Standard" : "Free";

    /// <summary>Called once at startup: resume the saved session or show sign-in.</summary>
    public async Task StartAsync(bool connectRealtime = true)
    {
        if (!_session.IsSignedIn)
        {
            _navigation.NavigateTo(Pages.SignIn);
            return;
        }
        var ok = await RunAsync(() => _session.StartAsync(connectRealtime));
        _navigation.NavigateTo(ok ? Pages.Home : Pages.SignIn);
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        if (page == Pages.Compose)
        {
            _navigation.NavigateTo(Pages.Compose);
            return;
        }
        _navigation.NavigateTo(page);
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    /// <summary>Search box: a pasted InterlinedList link opens in-app; anything else searches.</summary>
    [RelayCommand]
    private async Task SubmitSearchAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0) return;
        if (await _links.TryOpenAsync(text)) return;
        _navigation.NavigateTo(Pages.Search, text);
    }

    [RelayCommand]
    private async Task SwitchAccountAsync(AccountSession account)
    {
        if (account.AccountId == _session.Account?.AccountId) return;
        _session.Sessions.Activate(account.AccountId);
        _session.Clear();
        if (await RunAsync(() => _session.StartAsync())) _navigation.NavigateTo(Pages.Home);
    }

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        if (_session.Sessions.Accounts.Count >= SessionStore.MaxAccounts)
        {
            await _dialogs.ShowMessageAsync("Accounts on this device",
                $"You can stay signed in to up to {SessionStore.MaxAccounts} accounts.");
            return;
        }
        await _session.StopRealtimeAsync();
        _navigation.NavigateTo(Pages.SignIn);
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (!await _dialogs.ConfirmAsync("Sign out", "Sign out of this account on this PC?", "Sign out")) return;
        await _session.StopRealtimeAsync();
        await _auth.LogoutAsync();
        _session.Clear();
        ReloadAccounts();
        await StartAsync();
    }

    [RelayCommand]
    private Task OpenHelpAsync() => _launcher.OpenAsync(new Uri("https://interlinedlist.com/help"));

    public Task<bool> OpenLinkAsync(string link) => _links.TryOpenAsync(link);

    public void ReloadAccounts()
    {
        Accounts.Clear();
        foreach (var a in _session.Sessions.Accounts) Accounts.Add(a);
    }

    private void RefreshBanner()
    {
        var gate = _session.Gate;
        IsReadOnly = gate.Standing == "restricted";
        BannerMessage = gate.Standing switch
        {
            "restricted" => "Your account is restricted: you can read, but not post or create anything.",
            "suspended" => "Your account is suspended.",
            "banned" => "This account has been closed.",
            _ => gate.EmailVerified ? null : "Verify your email address to post, comment and publish.",
        };
        OnPropertyChanged(nameof(PlanLabel));
    }

    private async void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        await _session.StopRealtimeAsync();
        if (e.Reason != SessionEndReason.AccessEnded || e.Detail != "lapsed")
            _session.Sessions.Remove(e.AccountId);
        _session.Clear();
        ReloadAccounts();
        var message = e.Reason switch
        {
            SessionEndReason.AccessEnded => "Your access to InterlinedList has ended.",
            SessionEndReason.Revoked => "You were signed out.",
            _ => "Please sign in again.",
        };
        StatusMessage = message;
        _navigation.NavigateTo(Pages.SignIn);
    }
}
