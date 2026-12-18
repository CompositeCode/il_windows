using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// A profile (spec §13): header, bio, counts, tabs (posts, replies, media, dug, followers,
/// following, public lists, public documents, blog), the follow button, Follows you, mute,
/// block, report, and — on my own profile — Edit profile and follow requests.
/// Navigation parameter: a handle or id, <see cref="AppRoute.Profile"/>, or null for me.
/// </summary>
public sealed partial class ProfileViewModel : ViewModelBase
{
    public const string TabPosts = "posts";
    public const string TabReplies = "replies";
    public const string TabMedia = "media";
    public const string TabDug = "dug";
    public const string TabFollowers = "followers";
    public const string TabFollowing = "following";
    public const string TabLists = "lists";
    public const string TabDocuments = "documents";
    public const string TabBlog = "blog";
    public const string TabRequests = "requests";

    private readonly UsersClient _users;
    private readonly BlogClient _blog;
    private readonly AppSession _session;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly LinkNavigator _links;
    private readonly NotificationCenter _center;
    private string? _cursor;

    public ProfileViewModel(UsersClient users, BlogClient blog, AppSession session, INavigationService navigation,
        IDialogService dialogs, LinkNavigator links, NotificationCenter center)
    {
        _users = users;
        _blog = blog;
        _session = session;
        _navigation = navigation;
        _dialogs = dialogs;
        _links = links;
        _center = center;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMe), nameof(DisplayName), nameof(HandleText), nameof(Bio), nameof(IsPrivate),
        nameof(FollowersCount), nameof(FollowingCount), nameof(MessagesCount), nameof(Following), nameof(FollowLabel),
        nameof(FollowsYou), nameof(IsBlocking), nameof(IsMuting), nameof(CanFollow), nameof(Tabs), nameof(HasProfile))]
    private Profile? _profile;

    [ObservableProperty] private string _selectedTab = TabPosts;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isTabEmpty;
    [ObservableProperty] private long _incomingRequestCount;
    [ObservableProperty] private long _outgoingRequestCount;

    // Report flyout
    [ObservableProperty] private string _reportReason = "spam";
    [ObservableProperty] private string _reportDetail = "";

    public ObservableCollection<Message> Messages { get; } = new();
    public ObservableCollection<PersonItem> People { get; } = new();
    public ObservableCollection<List> Lists { get; } = new();
    public ObservableCollection<DocumentMeta> Documents { get; } = new();
    public ObservableCollection<BlogCard> BlogPosts { get; } = new();
    public ObservableCollection<PersonItem> IncomingRequests { get; } = new();
    public ObservableCollection<PersonItem> OutgoingRequests { get; } = new();

    public IReadOnlyList<FilterOption> ReportReasons { get; } =
        UsersClient.ReportReasons.Select(r => new FilterOption(r, SocialText.ReportReasonLabel(r))).ToList();

    public bool HasProfile => Profile is not null;
    public bool IsMe => Profile is not null && Profile.Id == _session.Me?.Id;
    public string DisplayName => Profile?.DisplayName ?? "";
    public string HandleText => Profile is null ? "" : "@" + Profile.Handle;
    public string? Bio => Profile?.Bio;
    public bool IsPrivate => Profile?.IsPrivate ?? false;
    public long FollowersCount => Profile?.Counts.Followers ?? 0;
    public long FollowingCount => Profile?.Counts.Following ?? 0;
    public long MessagesCount => Profile?.Counts.Messages ?? 0;
    /// <summary><c>none</c>, <c>pending</c> or <c>accepted</c>.</summary>
    public string Following => Profile?.Viewer?.Following ?? "none";
    public string FollowLabel => SocialText.FollowLabel(Following, IsPrivate);
    public bool FollowsYou => Profile?.Viewer?.FollowedBy ?? false;
    public bool IsBlocking => Profile?.Viewer?.Blocking ?? false;
    public bool IsMuting => Profile?.Viewer?.Muting ?? false;
    public bool CanFollow => Profile is not null && !IsMe && !IsBlocking;

    /// <summary>The tabs to show; follow requests only on my own profile.</summary>
    public IReadOnlyList<FilterOption> Tabs =>
    [
        new(TabPosts, "Posts"), new(TabReplies, "Replies"), new(TabMedia, "Media"), new(TabDug, "Dug"),
        new(TabFollowers, "Followers"), new(TabFollowing, "Following"),
        new(TabLists, "Lists"), new(TabDocuments, "Documents"), new(TabBlog, "Blog"),
        .. IsMe ? [new FilterOption(TabRequests, "Follow requests")] : Array.Empty<FilterOption>(),
    ];

    public override Task OnNavigatedToAsync(object? parameter)
    {
        var who = parameter switch
        {
            AppRoute.Profile p => p.Handle,
            string s when s.Length > 0 => s,
            _ => _session.Me?.Handle ?? _session.Me?.Id,
        };
        return who is null ? Task.CompletedTask : LoadAsync(who);
    }

    public async Task LoadAsync(string idOrHandle, string? tab = null)
    {
        var ok = await RunAsync(async () => Profile = await _users.GetProfileAsync(idOrHandle));
        if (!ok) return;
        await SelectTabAsync(tab ?? TabPosts);
        if (IsMe) await LoadRequestCountsAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => Profile is null ? Task.CompletedTask : LoadAsync(Profile.Id, SelectedTab);

    [RelayCommand]
    public Task SelectTabAsync(string tab)
    {
        SelectedTab = tab;
        return LoadTabAsync(reset: true);
    }

    [RelayCommand]
    private Task LoadMoreAsync() => _cursor is null ? Task.CompletedTask : LoadTabAsync(reset: false);

    private Task LoadTabAsync(bool reset)
    {
        if (Profile is null) return Task.CompletedTask;
        var id = Profile.Id;
        if (reset)
        {
            Messages.Clear(); People.Clear(); Lists.Clear(); Documents.Clear(); BlogPosts.Clear();
            IncomingRequests.Clear(); OutgoingRequests.Clear();
            _cursor = null;
        }
        var page = new PageRequest(25, reset ? null : _cursor);
        return RunAsync(async () =>
        {
            switch (SelectedTab)
            {
                case TabPosts or TabReplies or TabMedia or TabDug:
                    var messages = await _users.GetMessagesAsync(id, SelectedTab, page);
                    foreach (var m in messages.Data) Messages.Add(m);
                    Paged(messages.PageInfo);
                    break;
                case TabFollowers or TabFollowing:
                    var graph = SelectedTab == TabFollowers ? await _users.GetFollowersAsync(id, page) : await _users.GetFollowingAsync(id, page);
                    foreach (var g in graph.Data) People.Add(PersonItem.From(g));
                    Paged(graph.PageInfo);
                    break;
                case TabLists:
                    var lists = await _users.GetListsAsync(id, page: page);
                    foreach (var l in lists.Data) Lists.Add(l);
                    Paged(lists.PageInfo);
                    break;
                case TabDocuments:
                    var docs = await _users.GetDocumentsAsync(id, page: page);
                    foreach (var d in docs.Data) Documents.Add(d);
                    Paged(docs.PageInfo);
                    break;
                case TabBlog:
                    var posts = await _blog.ListMemberAsync(id, null, page);
                    foreach (var d in posts.Data) BlogPosts.Add(BlogCard.From(d, Profile.Handle));
                    Paged(posts.PageInfo);
                    break;
                case TabRequests:
                    var incoming = await _users.GetFollowRequestsAsync("incoming", new PageRequest(100));
                    var outgoing = await _users.GetFollowRequestsAsync("outgoing", new PageRequest(100));
                    IncomingRequests.Clear();
                    OutgoingRequests.Clear();
                    foreach (var p in incoming.Data) IncomingRequests.Add(PersonItem.From(p));
                    foreach (var p in outgoing.Data) OutgoingRequests.Add(PersonItem.From(p));
                    IncomingRequestCount = IncomingRequests.Count;
                    OutgoingRequestCount = OutgoingRequests.Count;
                    Paged(new PageInfo());
                    break;
            }
        });
    }

    private void Paged(PageInfo info)
    {
        _cursor = info.HasMore ? info.NextCursor : null;
        HasMore = _cursor is not null;
        IsTabEmpty = Messages.Count + People.Count + Lists.Count + Documents.Count + BlogPosts.Count
            + IncomingRequests.Count + OutgoingRequests.Count == 0;
    }

    // ── Follow ──

    /// <summary>Follow / Request to follow; Following or Requested → unfollow / withdraw the request.</summary>
    [RelayCommand]
    private Task ToggleFollowAsync()
    {
        if (Profile is null || IsMe) return Task.CompletedTask;
        var id = Profile.Id;
        return RunAsync(async () =>
        {
            if (Following == "none") await _users.FollowAsync(id);
            else await _users.UnfollowAsync(id);
            Profile = await _users.GetProfileAsync(id);
        });
    }

    /// <summary>Follow / unfollow someone in the followers/following tabs.</summary>
    [RelayCommand]
    private Task TogglePersonFollowAsync(PersonItem person) => RunAsync(async () =>
    {
        if (person.Following == "none") person.Following = (await _users.FollowAsync(person.Id)).Status;
        else
        {
            await _users.UnfollowAsync(person.Id);
            person.Following = "none";
        }
    }, showBusy: false);

    /// <summary>On my own Followers tab: stop someone following me.</summary>
    [RelayCommand]
    private async Task RemoveFollowerAsync(PersonItem person)
    {
        if (!IsMe) return;
        if (!await _dialogs.ConfirmAsync("Remove follower", $"Remove {person.HandleText} from your followers? They won't be told.", "Remove")) return;
        if (await RunAsync(() => _users.RemoveFollowerAsync(person.Id))) People.Remove(person);
    }

    [RelayCommand]
    private async Task ApproveRequestAsync(PersonItem person)
    {
        if (!await RunAsync(() => _users.ApproveFollowRequestAsync(person.Id))) return;
        IncomingRequests.Remove(person);
        IncomingRequestCount = IncomingRequests.Count;
        StatusMessage = $"{person.HandleText} can now follow you.";
        await _center.RefreshCountsAsync();
    }

    [RelayCommand]
    private async Task RejectRequestAsync(PersonItem person)
    {
        if (!await RunAsync(() => _users.RejectFollowRequestAsync(person.Id))) return;
        IncomingRequests.Remove(person);
        IncomingRequestCount = IncomingRequests.Count;
        await _center.RefreshCountsAsync();
    }

    /// <summary>Withdraws a request I sent.</summary>
    [RelayCommand]
    private async Task CancelRequestAsync(PersonItem person)
    {
        if (!await RunAsync(() => _users.UnfollowAsync(person.Id))) return;
        OutgoingRequests.Remove(person);
        OutgoingRequestCount = OutgoingRequests.Count;
    }

    private async Task LoadRequestCountsAsync()
    {
        await RunAsync(async () =>
        {
            var counts = await _users.GetFollowRequestCountsAsync();
            IncomingRequestCount = counts.Incoming;
            OutgoingRequestCount = counts.Outgoing;
        }, showBusy: false);
    }

    // ── Safety ──

    [RelayCommand]
    private Task ToggleMuteAsync()
    {
        if (Profile is null || IsMe) return Task.CompletedTask;
        var id = Profile.Id;
        var muting = IsMuting;
        return RunAsync(async () =>
        {
            if (muting) await _users.UnmuteAsync(id);
            else await _users.MuteAsync(id);
            Profile = await _users.GetProfileAsync(id);
            StatusMessage = muting ? $"Unmuted {HandleText}." : $"Muted {HandleText}. You won't see their posts in your timeline.";
        });
    }

    /// <summary>Block asks first; unblock doesn't.</summary>
    [RelayCommand]
    private async Task ToggleBlockAsync()
    {
        if (Profile is null || IsMe) return;
        var id = Profile.Id;
        var blocking = IsBlocking;
        if (!blocking && !await _dialogs.ConfirmAsync($"Block {HandleText}?",
                "They won't be able to follow you or see your posts, and you won't see theirs. Blocking also removes them as a follower.",
                "Block", destructive: true))
            return;
        await RunAsync(async () =>
        {
            if (blocking) await _users.UnblockAsync(id);
            else await _users.BlockAsync(id);
            Profile = await _users.GetProfileAsync(id);
            StatusMessage = blocking ? $"Unblocked {HandleText}." : $"Blocked {HandleText}.";
        });
    }

    /// <summary>Files a report with <see cref="ReportReason"/> and optional <see cref="ReportDetail"/>.</summary>
    [RelayCommand]
    private Task ReportAsync()
    {
        if (Profile is null || IsMe) return Task.CompletedTask;
        var id = Profile.Id;
        return RunAsync(async () =>
        {
            await _users.ReportAsync(id, ReportReason, ReportDetail);
            ReportDetail = "";
            StatusMessage = "Thanks. We'll review your report.";
        });
    }

    // ── Navigation ──

    [RelayCommand]
    private void EditProfile() => _navigation.NavigateTo(Pages.Settings, "profile");

    [RelayCommand]
    private void OpenMessage(Message message) => _navigation.NavigateTo(Pages.Thread, message.Id);

    [RelayCommand]
    private void OpenPerson(PersonItem person) => _navigation.NavigateTo(Pages.Profile, person.Handle);

    [RelayCommand]
    private Task OpenListAsync(List list) => _links.TryOpenAsync(list.Route);

    [RelayCommand]
    private Task OpenDocumentAsync(DocumentMeta doc) => _links.TryOpenAsync(doc.Route);

    [RelayCommand]
    private void OpenBlogPost(BlogCard card) => _navigation.NavigateTo(Pages.BlogPost, card.ToRoute());

    [RelayCommand]
    private void OpenBlog()
    {
        if (Profile is not null) _navigation.NavigateTo(Pages.Blog, new AppRoute.MemberBlog(Profile.Handle, null, null));
    }
}
