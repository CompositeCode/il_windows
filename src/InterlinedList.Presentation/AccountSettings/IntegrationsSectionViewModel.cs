using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>A connected account with its health.</summary>
public sealed record IntegrationItem(Integration Account)
{
    public string Id => Account.Id;
    public string Platform => Account.Platform;
    public string PlatformName => PreferencesSectionViewModel.PlatformName(Account.Platform);
    public string Name => Account.Display ?? Account.Handle ?? PlatformName;
    public string? Handle => Account.InstanceHost is { } host && Account.Handle is { } h ? $"{h}@{host}" : Account.Handle;
    public bool IsDefault => Account.IsDefault;
    public bool NeedsReconnect => Account.Health is "needs_reconnect" or "revoked";

    public string HealthText => Account.Health switch
    {
        "ok" => "Connected",
        "expiring_soon" => "Connection expires soon — reconnect to keep cross-posting",
        "needs_reconnect" => "Needs reconnecting",
        "revoked" => "Access was revoked — reconnect",
        var h => h,
    };
}

/// <summary>A network the app can link (<c>NativeLinkProvider</c>).</summary>
public sealed record LinkProviderItem(string Provider, string Name);

/// <summary>A LinkedIn profile or company page that can be a default cross-posting target.</summary>
public sealed partial class LinkedInTargetItem(LinkedInTarget target) : ObservableObject
{
    public LinkedInTarget Target { get; } = target;
    public string Id => Target.Id;
    public string Name => Target.Name ?? Target.Urn ?? Target.Id;
    public string Kind => Target.Kind == "organization" ? "Company page" : "Profile";
    [ObservableProperty] private bool _isDefault = target.IsDefault;
}

/// <summary>
/// Settings → Integrations (spec §10.7, §4.4). Connecting (or reconnecting) any of the five
/// networks runs the native link flow: <c>link/start</c> with
/// <c>return_to: interlinedlist://oauth/{provider}</c> → the browser → the app is activated with
/// <c>interlinedlist://oauth/{provider}?code=&amp;state=</c> (handled through <see cref="LinkNavigator"/>)
/// → <c>POST …/link</c> within the state's 10-minute window. These accounts are never used for sign-in.
/// </summary>
public sealed partial class IntegrationsSectionViewModel : SettingsSectionViewModel
{
    public static readonly TimeSpan LinkWindow = TimeSpan.FromMinutes(10);

    public static readonly IReadOnlyList<LinkProviderItem> Providers =
    [
        new("github", "GitHub"), new("linkedin", "LinkedIn"), new("mastodon", "Mastodon"), new("bluesky", "Bluesky"), new("twitter", "X"),
    ];

    private readonly IntegrationsClient _client;
    private readonly IDialogService _dialogs;
    private readonly ILauncher _launcher;
    private readonly INavigationService _navigation;
    private PendingLink? _pending;

    private sealed record PendingLink(string Provider, string State, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt);

    public IntegrationsSectionViewModel(IntegrationsClient client, IDialogService dialogs, ILauncher launcher, LinkNavigator links,
        INavigationService navigation) : base(navigation)
    {
        _client = client;
        _dialogs = dialogs;
        _launcher = launcher;
        _navigation = navigation;
        links.Register(OnRouteAsync);
    }

    public ObservableCollection<IntegrationItem> Accounts { get; } = new();
    public ObservableCollection<LinkedInTargetItem> LinkedInTargets { get; } = new();

    [ObservableProperty] private string? _linkingProvider;

    public bool HasLinkedIn => Accounts.Any(a => a.Platform == "linkedin");

    public bool IsLinking => _pending is not null;

    public const string SignInNote = "Connected accounts are used for cross-posting and GitHub lists. They're never used to sign in to InterlinedList.";

    public string SignInNoteText => SignInNote;

    public IReadOnlyList<LinkProviderItem> ProviderItems => Providers;

    protected override async Task LoadCoreAsync()
    {
        await LoadAccountsAsync();
    }

    private async Task LoadAccountsAsync()
    {
        var accounts = await _client.ListAsync();
        Accounts.Clear();
        foreach (var a in accounts.OrderBy(a => a.Platform).ThenBy(a => a.Handle)) Accounts.Add(new IntegrationItem(a));
        OnPropertyChanged(nameof(HasLinkedIn));
        LinkedInTargets.Clear();
        if (HasLinkedIn)
            foreach (var t in await _client.GetLinkedInTargetsAsync()) LinkedInTargets.Add(new LinkedInTargetItem(t));
    }

    private void Replace(Integration updated)
    {
        var i = Accounts.ToList().FindIndex(a => a.Id == updated.Id);
        if (i >= 0) Accounts[i] = new IntegrationItem(updated);
        else Accounts.Add(new IntegrationItem(updated));
        OnPropertyChanged(nameof(HasLinkedIn));
    }

    // ── Per account ──

    [RelayCommand]
    private async Task VerifyAsync(IntegrationItem? item)
    {
        if (item is null) return;
        if (await SectionRunAsync(async () => Replace(await _client.VerifyAsync(item.Id))))
            MarkSaved(item.Platform is "x" or "bluesky" ? "Checking — the result appears shortly." : "Checked.");
    }

    [RelayCommand]
    private async Task MakeDefaultAsync(IntegrationItem? item)
    {
        if (item is null) return;
        if (await SectionRunAsync(async () =>
            {
                await _client.SetDefaultAsync(item.Id, true);
                await LoadAccountsAsync(); // other accounts on the platform lose their default
            }))
            MarkSaved($"{item.Name} is your default {item.PlatformName} account.");
    }

    [RelayCommand]
    private async Task RenameAsync(IntegrationItem? item)
    {
        if (item is null) return;
        var label = await _dialogs.PromptAsync("Label", "A name for this account (up to 80 characters). Leave empty to use its own name.", item.Name);
        if (label is null) return;
        if (label.Trim().Length > 80)
        {
            ErrorMessage = "Labels can be up to 80 characters.";
            return;
        }
        if (await SectionRunAsync(async () => Replace(await _client.SetLabelAsync(item.Id, label)))) MarkSaved();
    }

    [RelayCommand]
    private async Task DisconnectAsync(IntegrationItem? item)
    {
        if (item is null) return;
        if (!await _dialogs.ConfirmAsync("Disconnect", $"Disconnect {item.Name} ({item.PlatformName})? Its access is removed and cross-posting to it stops.",
                "Disconnect", destructive: true))
            return;
        if (await SectionRunAsync(async () =>
            {
                await _client.DisconnectAsync(item.Id);
                await LoadAccountsAsync();
            }))
            MarkSaved("Disconnected.");
    }

    [RelayCommand]
    private Task ReconnectAsync(IntegrationItem? item) =>
        item is null ? Task.CompletedTask
            : ConnectCoreAsync(IntegrationsClient.ProviderFor(item.Platform), item.Account.InstanceHost, item.Account.Handle);

    // ── Connect ──

    [RelayCommand]
    private Task ConnectAsync(string? provider) =>
        string.IsNullOrEmpty(provider) ? Task.CompletedTask : ConnectCoreAsync(provider, null, null);

    private async Task ConnectCoreAsync(string provider, string? knownInstance, string? knownHandle)
    {
        string? instance = null, handle = null;
        if (provider == "mastodon")
        {
            instance = knownInstance ?? await _dialogs.PromptAsync("Connect Mastodon", "Which server is your Mastodon account on?", "mastodon.social");
            instance = NormalizeHost(instance);
            if (instance is null) return;
        }
        else if (provider == "bluesky")
        {
            handle = knownHandle ?? await _dialogs.PromptAsync("Connect Bluesky", "Your Bluesky handle (or DID).", "you.bsky.social");
            handle = handle?.Trim().TrimStart('@');
            if (string.IsNullOrEmpty(handle)) return;
        }

        IntegrationLinkStart? start = null;
        if (!await SectionRunAsync(async () =>
                start = await _client.StartLinkAsync(provider, IntegrationsClient.ReturnUrlFor(provider), instance, handle)) || start is null)
            return;
        var now = DateTimeOffset.UtcNow;
        var expires = DateTimeOffset.TryParse(start.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var e) ? e : now + LinkWindow;
        _pending = new PendingLink(provider, start.State, now, expires < now + LinkWindow ? expires : now + LinkWindow);
        LinkingProvider = provider;
        OnPropertyChanged(nameof(IsLinking));
        StatusMessage = $"Finish connecting {ProviderName(provider)} in your browser. You'll come back here when you're done.";
        await _launcher.OpenAsync(new Uri(start.AuthorizeUrl));
    }

    public static string? NormalizeHost(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (!t.Contains("://"))
        {
            t = t.TrimStart('@');
            if (t.Contains('@')) t = t[(t.LastIndexOf('@') + 1)..]; // user@host
            t = "https://" + t;
        }
        if (Uri.TryCreate(t, UriKind.Absolute, out var uri) && uri.Host.Contains('.'))
            return uri.Host.ToLowerInvariant();
        return null;
    }

    public static string ProviderName(string provider) =>
        Providers.FirstOrDefault(p => p.Provider == provider)?.Name ?? provider;

    [RelayCommand]
    private void CancelLinking()
    {
        _pending = null;
        LinkingProvider = null;
        StatusMessage = null;
        OnPropertyChanged(nameof(IsLinking));
    }

    /// <summary>Handles <c>interlinedlist://oauth/{provider}</c> when Windows hands it to the app.</summary>
    private async Task<bool> OnRouteAsync(AppRoute route)
    {
        if (route is not AppRoute.OAuthCallback callback) return false;
        await FinishLinkAsync(callback);
        _navigation.NavigateTo(Pages.Settings, "integrations");
        return true;
    }

    public async Task FinishLinkAsync(AppRoute.OAuthCallback callback)
    {
        var pending = _pending;
        var provider = callback.Provider;
        var name = ProviderName(provider);
        if (pending is null || pending.Provider != provider)
        {
            ErrorMessage = $"This {name} sign-in wasn't started from this app, or it already finished. Choose Connect to try again.";
            return;
        }
        if (!string.IsNullOrEmpty(callback.Error))
        {
            ClearPending();
            ErrorMessage = callback.Error is "access_denied"
                ? $"Connecting {name} was cancelled."
                : $"{name} didn't connect ({callback.Error}). Try again.";
            return;
        }
        if (callback.State != pending.State)
        {
            ErrorMessage = $"That {name} sign-in doesn't match the one this app started. Choose Connect to try again.";
            return;
        }
        if (DateTimeOffset.UtcNow > pending.ExpiresAt)
        {
            ClearPending();
            ErrorMessage = $"Connecting {name} took longer than 10 minutes. Choose Connect to try again.";
            return;
        }
        if (string.IsNullOrEmpty(callback.Code))
        {
            ClearPending();
            ErrorMessage = $"{name} didn't send a sign-in code. Try again.";
            return;
        }
        ClearPending();
        Integration? linked = null;
        var ok = await SectionRunAsync(async () =>
        {
            linked = await _client.FinishLinkAsync(provider, callback.Code, callback.State!, callback.Iss);
            await LoadAccountsAsync();
            IsLoaded = true;
        });
        if (ok && linked is not null)
        {
            StatusMessage = null;
            MarkSaved($"Connected {name}{(linked.Handle is { } h ? " (" + h + ")" : "")}.");
        }
        else if (LastError is { } e && e.Is("account_linked_elsewhere"))
        {
            ErrorMessage = $"That {name} account is connected to another InterlinedList account.";
        }
        else if (LastError is { } s && s.Is("invalid_state"))
        {
            ErrorMessage = $"That {name} sign-in expired. Choose Connect to try again.";
        }
    }

    private void ClearPending()
    {
        _pending = null;
        LinkingProvider = null;
        OnPropertyChanged(nameof(IsLinking));
    }

    /// <summary>Re-reads the accounts when the app is activated again (after the browser).</summary>
    public async Task RefreshOnActivateAsync()
    {
        if (!IsLoaded) return;
        await SectionRunAsync(LoadAccountsAsync, showBusy: false);
    }

    // ── LinkedIn ──

    [RelayCommand]
    private async Task SyncLinkedInPagesAsync()
    {
        var ok = await SectionRunAsync(async () =>
        {
            var targets = await _client.SyncLinkedInPagesAsync();
            LinkedInTargets.Clear();
            foreach (var t in targets) LinkedInTargets.Add(new LinkedInTargetItem(t));
        });
        if (ok) MarkSaved("Company pages updated.");
        else if (LastError is { } e && e.Is("org_scope_missing"))
            ErrorMessage = "To post to company pages, reconnect LinkedIn on the website with company pages turned on.";
    }

    [RelayCommand]
    private async Task SaveLinkedInDefaultsAsync()
    {
        var ids = LinkedInTargets.Where(t => t.IsDefault && t.Target.OrgId is null).Select(t => t.Id).ToList();
        if (await SectionRunAsync(async () =>
            {
                var saved = await _client.SetLinkedInDefaultsAsync(ids);
                foreach (var t in LinkedInTargets) t.IsDefault = saved.Contains(t.Id);
            }))
            MarkSaved();
    }
}
