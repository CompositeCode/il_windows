using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>A person or organization with access. Changing <see cref="Role"/> saves it.</summary>
public sealed partial class GrantItem : ObservableObject
{
    private readonly Func<GrantItem, string, string, Task>? _onRoleChanged;
    private bool _reverting;

    public GrantItem(ShareGrant model, IReadOnlyList<FilterOption> roleOptions, bool canEdit, Func<GrantItem, string, string, Task>? onRoleChanged)
    {
        Model = model;
        _role = model.Role;
        RoleOptions = roleOptions;
        CanEdit = canEdit;
        _onRoleChanged = onRoleChanged;
    }

    public ShareGrant Model { get; private set; }
    public string Id => Model.Id;
    public string Name => Model.Principal?.DisplayName is { Length: > 0 } n ? n : Model.PrincipalId;
    public string? Handle => Model.Principal?.Handle is { Length: > 0 } h ? "@" + h : null;
    public bool IsOrg => Model.PrincipalType == "org";
    public string? InheritedFrom => Model.InheritedFrom;
    public bool IsInherited => Model.InheritedFrom is not null;
    public IReadOnlyList<FilterOption> RoleOptions { get; }
    /// <summary>Only a role up to mine can be given, and inherited grants are changed on the folder.</summary>
    public bool CanEdit { get; }

    [ObservableProperty] private string _role;

    public string RoleLabel => SocialText.RoleLabel(Role);

    partial void OnRoleChanged(string? oldValue, string newValue)
    {
        OnPropertyChanged(nameof(RoleLabel));
        if (_reverting || oldValue is null || oldValue == newValue || _onRoleChanged is null) return;
        _ = _onRoleChanged(this, oldValue, newValue);
    }

    internal void Update(ShareGrant model)
    {
        Model = model;
        SetRoleQuietly(model.Role);
    }

    internal void SetRoleQuietly(string role)
    {
        _reverting = true;
        try { Role = role; }
        finally { _reverting = false; }
    }
}

/// <summary>A share link. The token isn't listed again after creation.</summary>
public sealed record LinkItem(ShareLink Model)
{
    public string Id => Model.Id;
    public string Description
    {
        get
        {
            var parts = new List<string> { SocialText.RoleLabel(Model.Role) };
            parts.Add(Model.ExpiresAt is { } e ? $"expires {e.ToLocalTime():MMM d, yyyy}" : "never expires");
            if (Model.HasPassword) parts.Add("password");
            if (Model.RequiresSignIn) parts.Add("sign-in required");
            return string.Join(" · ", parts);
        }
    }
    public string CreatedText => $"Created {Model.CreatedAt.ToLocalTime():MMM d, yyyy}";
}

public sealed record InviteItem(ShareInvite Model)
{
    public string Id => Model.Id;
    public string Email => Model.Email;
    public string Description => SocialText.RoleLabel(Model.Role) + (Model.ExpiresAt is { } e ? $" · expires {e.ToLocalTime():MMM d}" : "");
}

/// <summary>
/// The shared Share dialog (spec §7.9, §8.7, §11) for lists, documents and folders: who has access
/// and my role, invite by handle or email, change roles (up to my own) and revoke, share links
/// (role, expiry, optional password; the URL is shown once), revoke invites, and Watch.
/// It runs inside a ContentDialog, so it never opens another dialog.
/// </summary>
public sealed partial class ShareViewModel : ViewModelBase
{
    private readonly SharingClient _sharing;
    private readonly IClipboard _clipboard;

    public ShareViewModel(SharingClient sharing, IClipboard clipboard)
    {
        _sharing = sharing;
        _clipboard = clipboard;
    }

    public ShareTarget? Target { get; private set; }

    public ObservableCollection<GrantItem> Grants { get; } = new();
    public ObservableCollection<LinkItem> Links { get; } = new();
    public ObservableCollection<InviteItem> Invites { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MyRoleLabel), nameof(CanManage), nameof(InviteRoleOptions), nameof(LinkRoleOptions), nameof(CanCreateLinks))]
    private string _myRole = "none";

    [ObservableProperty] private string _visibility = "private";
    [ObservableProperty] private string _title = "";

    // Invite
    [ObservableProperty] private string _inviteText = "";
    [ObservableProperty] private string _inviteRole = "viewer";

    // New link
    [ObservableProperty] private string _linkRole = "viewer";
    [ObservableProperty] private string _linkExpiry = "never";
    [ObservableProperty] private string _linkPassword = "";
    [ObservableProperty] private bool _usePassword;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewLink))]
    private string? _newLinkUrl;

    // Watch
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WatchLabel))]
    private bool _isWatching;
    [ObservableProperty] private string _watchMode = "digest";

    public string MyRoleLabel => SocialText.RoleLabel(MyRole);
    public string WatchLabel => IsWatching ? "Stop watching" : "Watch";
    /// <summary>Managers and owners manage access; others only see their role and can watch.</summary>
    public bool CanManage => SharingClient.RoleRank(MyRole) >= SharingClient.RoleRank("manager");
    public bool CanCreateLinks => CanManage;
    public bool HasNewLink => !string.IsNullOrEmpty(NewLinkUrl);
    public string VisibilityLabel => Visibility switch
    {
        "public" => "Public",
        "link" => "Anyone with the link",
        "org" => "Your organization",
        _ => "Private",
    };

    public IReadOnlyList<FilterOption> InviteRoleOptions => RolesUpTo(SharingClient.GrantRoles);
    public IReadOnlyList<FilterOption> LinkRoleOptions => RolesUpTo(SharingClient.LinkRoles);
    public IReadOnlyList<FilterOption> ExpiryOptions { get; } =
        SharingClient.LinkExpiries.Select(e => new FilterOption(e, SocialText.ExpiryLabel(e))).ToList();
    public IReadOnlyList<FilterOption> WatchModeOptions { get; } =
        [new("digest", "Daily digest"), new("immediate", "Every change")];

    partial void OnVisibilityChanged(string value) => OnPropertyChanged(nameof(VisibilityLabel));

    /// <summary>Loads access for a list, document or folder.</summary>
    public async Task LoadAsync(ShareTarget target)
    {
        Target = target;
        Title = target.Title;
        NewLinkUrl = null;
        await ReloadAsync();
        IsWatching = await _sharing.TryGetWatchingAsync(target.ResourceType, target.Id) ?? IsWatching;
    }

    [RelayCommand]
    public Task ReloadAsync() => Target is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var access = await _sharing.GetAccessAsync(Target.ResourceType, Target.Id);
        Apply(access);
    });

    private void Apply(AccessSummary access)
    {
        MyRole = access.MyRole;
        Visibility = access.Visibility;
        var options = InviteRoleOptions;
        Grants.Clear();
        foreach (var g in access.Grants)
            Grants.Add(new GrantItem(g, options, CanManage && g.InheritedFrom is null && SharingClient.RoleRank(g.Role) <= SharingClient.RoleRank(MyRole),
                OnGrantRoleChangedAsync));
        Links.Clear();
        foreach (var l in access.Links.Where(l => l.RevokedAt is null)) Links.Add(new LinkItem(l));
        Invites.Clear();
        foreach (var i in access.Invites) Invites.Add(new InviteItem(i));
        if (!InviteRoleOptions.Any(o => o.Value == InviteRole)) InviteRole = "viewer";
        if (!LinkRoleOptions.Any(o => o.Value == LinkRole)) LinkRole = "viewer";
    }

    // ── Invite ──

    /// <summary>"@handle" or "handle" grants a person directly; an email address sends an invitation.</summary>
    [RelayCommand]
    private Task InviteAsync()
    {
        var text = InviteText.Trim();
        if (Target is not { } t || text.Length == 0) return Task.CompletedTask;
        if (SharingClient.RoleRank(InviteRole) > SharingClient.RoleRank(MyRole))
        {
            ErrorMessage = $"You can give a role up to your own ({MyRoleLabel}).";
            return Task.CompletedTask;
        }
        var isEmail = text.Contains('@') && !text.StartsWith('@');
        return RunAsync(async () =>
        {
            if (isEmail)
            {
                await _sharing.InviteByEmailAsync(t.ResourceType, t.Id, text, InviteRole);
                StatusMessage = $"Invitation sent to {text}.";
            }
            else
            {
                await _sharing.GrantToHandleAsync(t.ResourceType, t.Id, text, InviteRole);
                StatusMessage = $"Shared with @{text.TrimStart('@')} as {SocialText.RoleLabel(InviteRole)}.";
            }
            InviteText = "";
            Apply(await _sharing.GetAccessAsync(t.ResourceType, t.Id));
        });
    }

    // ── Grants ──

    /// <summary>Changes a grant's role (up to mine). Restores the old role if it fails.</summary>
    public Task ChangeRoleAsync(GrantItem grant, string role)
    {
        var old = grant.Role;
        if (old == role) return Task.CompletedTask;
        grant.SetRoleQuietly(role);
        return OnGrantRoleChangedAsync(grant, old, role);
    }

    private async Task OnGrantRoleChangedAsync(GrantItem grant, string oldRole, string newRole)
    {
        if (Target is not { } t) return;
        if (!grant.CanEdit || SharingClient.RoleRank(newRole) > SharingClient.RoleRank(MyRole))
        {
            ErrorMessage = $"You can give a role up to your own ({MyRoleLabel}).";
            grant.SetRoleQuietly(oldRole);
            return;
        }
        var ok = await RunAsync(async () =>
        {
            grant.Update(await _sharing.ChangeGrantRoleAsync(t.ResourceType, t.Id, grant.Id, newRole));
            StatusMessage = $"{grant.Name} is now {SocialText.RoleLabel(newRole)}.";
        }, showBusy: false);
        if (!ok) grant.SetRoleQuietly(oldRole);
    }

    [RelayCommand]
    private Task RevokeGrantAsync(GrantItem grant)
    {
        if (Target is not { } t) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await _sharing.RevokeGrantAsync(t.ResourceType, t.Id, grant.Id);
            Grants.Remove(grant);
            StatusMessage = $"Removed {grant.Name}'s access.";
        });
    }

    // ── Links ──

    /// <summary>Creates a link; its URL (with the token) is shown once, in <see cref="NewLinkUrl"/>.</summary>
    [RelayCommand]
    private Task CreateLinkAsync()
    {
        if (Target is not { } t) return Task.CompletedTask;
        var password = UsePassword ? LinkPassword : null;
        if (password is not null && password.Length < SharingClient.MinPasswordLength)
        {
            ErrorMessage = $"Use a password of at least {SharingClient.MinPasswordLength} characters.";
            return Task.CompletedTask;
        }
        if (!SharingClient.LinkRoles.Contains(LinkRole) || SharingClient.RoleRank(LinkRole) > SharingClient.RoleRank(MyRole))
        {
            ErrorMessage = "Links can give Viewer, Commenter or Editor, up to your own role.";
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var link = await _sharing.CreateLinkAsync(t.ResourceType, t.Id, LinkRole, LinkExpiry, password);
            NewLinkUrl = link.Url ?? (link.Token is { } token ? Core.Links.LinkRouter.ToWebUrl("/s/" + token).ToString() : null);
            LinkPassword = "";
            UsePassword = false;
            Apply(await _sharing.GetAccessAsync(t.ResourceType, t.Id));
            StatusMessage = "Link created. Copy it now — it won't be shown again.";
        });
    }

    [RelayCommand]
    private void CopyNewLink()
    {
        if (NewLinkUrl is null) return;
        _clipboard.SetText(NewLinkUrl);
        StatusMessage = "Link copied.";
    }

    /// <summary>Hides the new link for good.</summary>
    [RelayCommand]
    private void DismissNewLink() => NewLinkUrl = null;

    [RelayCommand]
    private Task RevokeLinkAsync(LinkItem link)
    {
        if (Target is not { } t) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await _sharing.RevokeLinkAsync(t.ResourceType, t.Id, link.Id);
            Links.Remove(link);
            StatusMessage = "Link revoked. Anyone using it loses access.";
        });
    }

    [RelayCommand]
    private Task RevokeInviteAsync(InviteItem invite)
    {
        if (Target is not { } t) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await _sharing.RevokeInviteAsync(t.ResourceType, t.Id, invite.Id);
            Invites.Remove(invite);
            StatusMessage = $"Invitation to {invite.Email} revoked.";
        });
    }

    // ── Watch ──

    [RelayCommand]
    private Task ToggleWatchAsync()
    {
        if (Target is not { } t) return Task.CompletedTask;
        var watching = IsWatching;
        return RunAsync(async () =>
        {
            if (watching)
            {
                await _sharing.UnwatchAsync(t.ResourceType, t.Id);
                IsWatching = false;
                StatusMessage = "You'll no longer get updates about this.";
            }
            else
            {
                var state = await _sharing.WatchAsync(t.ResourceType, t.Id, WatchMode);
                IsWatching = state.Watching;
                WatchMode = state.Mode;
                StatusMessage = state.Mode == "immediate" ? "You'll be notified of every change." : "You'll get a daily digest of changes.";
            }
        });
    }

    private IReadOnlyList<FilterOption> RolesUpTo(IReadOnlyList<string> roles) =>
        roles.Where(r => SharingClient.RoleRank(r) <= Math.Max(SharingClient.RoleRank(MyRole), 1))
            .Select(r => new FilterOption(r, SocialText.RoleLabel(r))).ToList();
}
