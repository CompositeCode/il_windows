using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Links;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>Build-time options for the read-only blog (spec §12).</summary>
public sealed class BlogOptions
{
    /// <summary>Show "Subscribe by email" (the blog's only write). Hide for strict read-only builds.</summary>
    public bool ShowSubscribe { get; init; } = true;
}

/// <summary>
/// The Blog index (spec §12): the official InterlinedList Blog and member blogs by handle, as
/// cards, with a server-side tag filter, paging and optional email subscription.
/// Navigation parameter: <see cref="AppRoute.OfficialBlog"/>, <see cref="AppRoute.MemberBlog"/>, a handle, or null.
/// </summary>
public sealed partial class BlogViewModel : ViewModelBase
{
    public const string Official = "official";
    public const string Member = "member";

    private readonly BlogClient _blog;
    private readonly UsersClient _users;
    private readonly INavigationService _navigation;
    private string? _cursor;
    private string? _memberId;

    public BlogViewModel(BlogClient blog, UsersClient users, INavigationService navigation, BlogOptions options)
    {
        _blog = blog;
        _users = users;
        _navigation = navigation;
        ShowSubscribe = options.ShowSubscribe;
    }

    public ObservableCollection<BlogCard> Posts { get; } = new();

    /// <summary>Tags seen on the loaded posts, for the filter chips.</summary>
    public ObservableCollection<string> AvailableTags { get; } = new();

    public bool ShowSubscribe { get; }

    /// <summary><see cref="Official"/> or <see cref="Member"/>.</summary>
    [ObservableProperty] private string _section = Official;
    [ObservableProperty] private string _memberHandle = "";
    [ObservableProperty] private string? _memberName;
    [ObservableProperty] private string? _tag;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _subscribeEmail = "";
    [ObservableProperty] private string? _subscribeMessage;

    public bool IsOfficial => Section == Official;
    public bool IsMember => Section == Member;
    public bool HasTag => !string.IsNullOrEmpty(Tag);

    public string Heading => IsOfficial ? "InterlinedList Blog" : MemberName is { Length: > 0 } n ? $"{n}'s blog" : "Member blogs";

    partial void OnSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsOfficial));
        OnPropertyChanged(nameof(IsMember));
        OnPropertyChanged(nameof(Heading));
    }

    partial void OnMemberNameChanged(string? value) => OnPropertyChanged(nameof(Heading));
    partial void OnTagChanged(string? value) => OnPropertyChanged(nameof(HasTag));

    public override Task OnNavigatedToAsync(object? parameter)
    {
        switch (parameter)
        {
            case AppRoute.MemberBlog m:
                Section = Member;
                MemberHandle = m.Handle;
                Tag = m.Tag;
                break;
            case AppRoute.OfficialBlog o:
                Section = Official;
                Tag = o.Tag;
                break;
            case string handle when handle.Length > 0:
                Section = Member;
                MemberHandle = handle.TrimStart('@');
                Tag = null;
                break;
        }
        return LoadAsync();
    }

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        Posts.Clear();
        AvailableTags.Clear();
        _cursor = null;
        if (IsOfficial)
        {
            MemberName = null;
            Append(await _blog.ListOfficialAsync(Tag, PageRequest.First(24)));
        }
        else
        {
            var handle = MemberHandle.Trim().TrimStart('@');
            if (handle.Length == 0) { UpdateState(); return; }
            var profile = await _users.GetProfileAsync(handle);
            _memberId = profile.Id;
            MemberHandle = profile.Handle;
            MemberName = profile.DisplayName;
            Append(await _blog.ListMemberAsync(profile.Id, Tag, PageRequest.First(24)), profile.Handle);
        }
    });

    [RelayCommand]
    private Task LoadMoreAsync() => _cursor is null ? Task.CompletedTask : RunAsync(async () =>
    {
        if (IsOfficial) Append(await _blog.ListOfficialAsync(Tag, new PageRequest(24, _cursor)));
        else if (_memberId is not null)
        {
            Append(await _blog.ListMemberAsync(_memberId, Tag, new PageRequest(24, _cursor)), MemberHandle);
        }
    });

    [RelayCommand]
    private Task ShowOfficialAsync()
    {
        Section = Official;
        Tag = null;
        return LoadAsync();
    }

    /// <summary>Opens a member's blog by the handle typed in <see cref="MemberHandle"/> (or the one given).</summary>
    [RelayCommand]
    private Task ShowMemberAsync(string? handle = null)
    {
        if (!string.IsNullOrWhiteSpace(handle)) MemberHandle = handle.Trim().TrimStart('@');
        Section = Member;
        Tag = null;
        return LoadAsync();
    }

    [RelayCommand]
    private Task FilterByTagAsync(string? tag)
    {
        Tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim().TrimStart('#');
        return LoadAsync();
    }

    [RelayCommand]
    private Task ClearTagAsync() => FilterByTagAsync(null);

    [RelayCommand]
    private void OpenPost(BlogCard card) => _navigation.NavigateTo(Pages.BlogPost, card.ToRoute());

    [RelayCommand]
    private void OpenAuthor(BlogCard card) => _navigation.NavigateTo(Pages.Profile, card.AuthorHandle);

    /// <summary>Double opt-in: the server always answers "pending" and emails a confirmation.</summary>
    [RelayCommand]
    private Task SubscribeAsync()
    {
        SubscribeMessage = null;
        var email = SubscribeEmail.Trim();
        if (!ShowSubscribe) return Task.CompletedTask;
        if (email.Length < 3 || !email.Contains('@'))
        {
            SubscribeMessage = "Enter an email address.";
            return Task.CompletedTask;
        }
        var blog = IsOfficial ? "official" : MemberHandle.Trim().TrimStart('@');
        return RunAsync(async () =>
        {
            await _blog.SubscribeAsync(email, blog);
            SubscribeMessage = $"Check {email} to confirm your subscription.";
            SubscribeEmail = "";
        });
    }

    private void Append(Page<BlogPost> page)
    {
        foreach (var p in page.Data) Posts.Add(BlogCard.From(p));
        Paged(page.PageInfo);
    }

    private void Append(Page<DocumentMeta> page, string handle)
    {
        foreach (var d in page.Data) Posts.Add(BlogCard.From(d, handle));
        Paged(page.PageInfo);
    }

    private void Paged(PageInfo info)
    {
        _cursor = info.HasMore ? info.NextCursor : null;
        UpdateState();
    }

    private void UpdateState()
    {
        HasMore = _cursor is not null;
        IsEmpty = Posts.Count == 0;
        foreach (var t in Posts.SelectMany(p => p.Tags))
            if (!AvailableTags.Contains(t, StringComparer.OrdinalIgnoreCase)) AvailableTags.Add(t);
    }
}
