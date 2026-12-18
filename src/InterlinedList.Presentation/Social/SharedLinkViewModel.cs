using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// Share-link tokens (and passwords) the app has opened, by resource id. Lists and Documents send
/// them as <c>X-Share-Token</c> / <c>X-Share-Password</c> when reading an item opened through a
/// link that wasn't added to the account.
/// </summary>
public sealed class ShareTokenStore
{
    private readonly ConcurrentDictionary<string, (string Token, string? Password)> _byResource = new();

    public void Remember(string resourceId, string token, string? password) => _byResource[resourceId] = (token, password);

    public void Forget(string resourceId) => _byResource.TryRemove(resourceId, out _);

    public bool TryGet(string resourceId, out string token, out string? password)
    {
        if (_byResource.TryGetValue(resourceId, out var v))
        {
            (token, password) = v;
            return true;
        }
        token = "";
        password = null;
        return false;
    }

    /// <summary>The headers to read a resource opened by link, or null.</summary>
    public IReadOnlyDictionary<string, string>? HeadersFor(string resourceId)
    {
        if (!TryGet(resourceId, out var token, out var password)) return null;
        var headers = new Dictionary<string, string> { ["X-Share-Token"] = token };
        if (!string.IsNullOrEmpty(password)) headers["X-Share-Password"] = password;
        return headers;
    }
}

/// <summary>
/// Opens <c>/s/{token}</c> share links and <c>/invites/{token}</c> email invites (spec §11):
/// resolves the link (asking for its password when needed), offers "Add to my account",
/// then opens the item; looks up and accepts invites.
/// </summary>
public sealed partial class SharedLinkViewModel : ViewModelBase
{
    private const int MaxPasswordAttempts = 5;

    private readonly SharingClient _sharing;
    private readonly IDialogService _dialogs;
    private readonly LinkNavigator _links;
    private readonly ShareTokenStore _tokens;

    public SharedLinkViewModel(SharingClient sharing, IDialogService dialogs, LinkNavigator links, ShareTokenStore tokens)
    {
        _sharing = sharing;
        _dialogs = dialogs;
        _links = links;
        _tokens = tokens;
    }

    [ObservableProperty] private SharedLinkResolved? _resolved;
    [ObservableProperty] private SharedLinkClaimed? _claimed;
    [ObservableProperty] private InviteLookup? _invite;
    [ObservableProperty] private InviteAccepted? _accepted;

    public string? Token { get; private set; }
    private string? _password;

    /// <summary>Resolves a link, offers to add it to my account, then opens it. False if it couldn't open.</summary>
    public async Task<bool> OpenLinkAsync(string token, bool offerClaim = true)
    {
        if (!await ResolveAsync(token)) return false;
        var r = Resolved!;
        if (offerClaim && await _dialogs.ConfirmAsync(r.Title,
                $"This was shared with you as {SocialText.RoleLabel(r.Role)}. Add it to your account so it stays in Shared with me?",
                "Add to my account", "Just open"))
        {
            if (!await ClaimAsync()) return false;
        }
        return await OpenResolvedAsync();
    }

    /// <summary>What the link opens; prompts for the password when the link has one.</summary>
    public async Task<bool> ResolveAsync(string token)
    {
        Token = token;
        Resolved = null;
        Claimed = null;
        ErrorMessage = null;
        string? password = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                IsBusy = true;
                Resolved = await _sharing.ResolveLinkAsync(token, password);
                _password = password;
                _tokens.Remember(Resolved.ResourceId, token, password);
                return true;
            }
            catch (ApiException e) when (e.Is("password_required") || e.Is("password_invalid"))
            {
                IsBusy = false;
                if (attempt >= MaxPasswordAttempts)
                {
                    ErrorMessage = "That password isn't right.";
                    await _dialogs.ShowMessageAsync("Can't open this link", ErrorMessage);
                    return false;
                }
                password = await _dialogs.PromptAsync("Password required",
                    e.Is("password_invalid") ? "That password isn't right. Try again." : "This link is protected with a password.",
                    "Password", secret: true);
                if (password is null) return false;
            }
            catch (ApiException e)
            {
                ErrorMessage = e.Is(ErrorCodes.NotFound)
                    ? "This link doesn't work any more. It may have expired or been revoked."
                    : ErrorPresenter.Describe(e);
                await _dialogs.ShowMessageAsync("Can't open this link", ErrorMessage);
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>"Add to my account": turns the link into a permanent grant (never lowering my role).</summary>
    public async Task<bool> ClaimAsync()
    {
        if (Token is null) return false;
        var token = Token;
        var ok = await RunAsync(async () =>
        {
            Claimed = await _sharing.ClaimLinkAsync(token, _password);
            StatusMessage = Claimed.Role == "owner" ? "This is yours already." : "Added to Shared with me.";
        });
        if (!ok && ErrorMessage is not null) await _dialogs.ShowMessageAsync("Couldn't add it", ErrorMessage);
        return ok;
    }

    public async Task<bool> OpenResolvedAsync()
    {
        var route = Claimed?.Route ?? Resolved?.Route;
        return route is not null && await _links.TryOpenAsync(route);
    }

    /// <summary>Looks up an email invite and, after asking, accepts it and opens the item.</summary>
    public async Task<bool> OpenInviteAsync(string token)
    {
        Invite = null;
        Accepted = null;
        if (!await RunAsync(async () => Invite = await _sharing.GetInviteAsync(token)))
        {
            await _dialogs.ShowMessageAsync("Can't open this invitation",
                LastError?.Is(ErrorCodes.NotFound) == true ? "This invitation doesn't exist." : ErrorMessage ?? "");
            return false;
        }
        var invite = Invite!;
        switch (invite.State)
        {
            case "accepted" when invite.AcceptedByMe && invite.Route is { } route:
                return await _links.TryOpenAsync(route);
            case "pending" when !invite.EmailMatches:
                ErrorMessage = "This invitation was sent to a different email address. Sign in with that address (verified) to accept it.";
                await _dialogs.ShowMessageAsync("Invitation for someone else", ErrorMessage);
                return false;
            case "pending":
                var title = invite.Title ?? "Shared item";
                if (!await _dialogs.ConfirmAsync("Accept invitation",
                        $"You're invited to {title} as {SocialText.RoleLabel(invite.Role)}.", "Accept", "Not now"))
                    return false;
                if (!await RunAsync(async () => Accepted = await _sharing.AcceptInviteAsync(token)))
                {
                    await _dialogs.ShowMessageAsync("Couldn't accept the invitation", ErrorMessage ?? "");
                    return false;
                }
                StatusMessage = $"You can now open {title}.";
                return await _links.TryOpenAsync(Accepted!.Route);
            default:
                ErrorMessage = invite.State switch
                {
                    "revoked" => "This invitation was withdrawn.",
                    "expired" => "This invitation has expired. Ask for a new one.",
                    "resource_deleted" => "The item this invitation was for has been deleted.",
                    _ => "This invitation has already been used.",
                };
                await _dialogs.ShowMessageAsync("Can't accept this invitation", ErrorMessage);
                return false;
        }
    }
}

/// <summary>Everything shared with me (<c>GET /v1/shared-with-me</c>), optionally by type.</summary>
public sealed partial class SharedWithMeViewModel : ViewModelBase
{
    private readonly SharingClient _sharing;
    private readonly LinkNavigator _links;

    public SharedWithMeViewModel(SharingClient sharing, LinkNavigator links)
    {
        _sharing = sharing;
        _links = links;
    }

    public ObservableCollection<SharedWithMeItem> Items { get; } = new();

    /// <summary>Null for everything, or <c>lists</c>, <c>documents</c>, <c>list-folders</c>, <c>doc-folders</c>.</summary>
    [ObservableProperty] private string? _typeFilter;
    [ObservableProperty] private bool _isEmpty;

    public override Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is string type && SharingClient.ResourceTypes.Contains(type)) TypeFilter = type;
        return LoadAsync();
    }

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        var result = await _sharing.GetSharedWithMeAsync(TypeFilter);
        Items.Clear();
        foreach (var item in result.Data) Items.Add(item);
        IsEmpty = Items.Count == 0;
    });

    [RelayCommand]
    private Task OpenAsync(SharedWithMeItem item) => _links.TryOpenAsync(item.Route);
}
