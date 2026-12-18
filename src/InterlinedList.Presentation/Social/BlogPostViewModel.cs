using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Links;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.ViewModels;

namespace InterlinedList.Presentation.Social;

/// <summary>
/// The blog post reader (spec §12): Markdown rendered to sanitised HTML for WebView2, hero image
/// and alt text, Open in browser, Copy link, Copy RSS/Atom feed URL. No authoring.
/// Navigation parameter: <see cref="AppRoute.OfficialBlog"/> or <see cref="AppRoute.MemberBlog"/> with a slug, or a <see cref="BlogCard"/>.
/// </summary>
public sealed partial class BlogPostViewModel : ViewModelBase
{
    private readonly BlogClient _blog;
    private readonly INavigationService _navigation;
    private readonly ILauncher _launcher;
    private readonly IClipboard _clipboard;
    private readonly LinkNavigator _links;

    public BlogPostViewModel(BlogClient blog, INavigationService navigation, ILauncher launcher, IClipboard clipboard, LinkNavigator links)
    {
        _links = links;
        _blog = blog;
        _navigation = navigation;
        _launcher = launcher;
        _clipboard = clipboard;
    }

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _authorName = "";
    [ObservableProperty] private string _authorHandle = "";
    [ObservableProperty] private DateTimeOffset? _publishedAt;
    [ObservableProperty] private string? _heroUrl;
    [ObservableProperty] private string? _heroAlt;
    [ObservableProperty] private string _markdown = "";
    /// <summary>The whole page for WebView2 (NavigateToString).</summary>
    [ObservableProperty] private string _html = "";
    [ObservableProperty] private string _slug = "";
    /// <summary>Null for the official blog.</summary>
    [ObservableProperty] private string? _memberHandle;
    [ObservableProperty] private string _route = "";

    public ObservableCollection<string> Tags { get; } = new();

    public bool IsOfficial => MemberHandle is null;
    public bool IsLoaded => Html.Length > 0;
    public string Byline => PublishedAt is { } d ? $"{AuthorName} · {d.ToLocalTime():MMMM d, yyyy}" : AuthorName;

    /// <summary>The post on the web.</summary>
    public Uri WebUrl => Route.Length > 0 ? LinkRouter.ToWebUrl(Route)
        : LinkRouter.ToWebUrl(IsOfficial ? $"/blog/{Slug}" : $"/@{MemberHandle}/blog/{Slug}");

    /// <summary>The RSS feed for this blog: <c>/blog/rss.xml</c> or <c>/@handle/blog/rss.xml</c>.</summary>
    public Uri RssFeedUrl => LinkRouter.ToWebUrl(IsOfficial ? "/blog/rss.xml" : $"/@{MemberHandle}/blog/rss.xml");

    /// <summary>The same feed as Atom (<c>?format=atom</c>).</summary>
    public Uri AtomFeedUrl => new(RssFeedUrl + "?format=atom");

    partial void OnHtmlChanged(string value) => OnPropertyChanged(nameof(IsLoaded));
    partial void OnMemberHandleChanged(string? value) => OnPropertyChanged(nameof(IsOfficial));

    public override Task OnNavigatedToAsync(object? parameter) => parameter switch
    {
        AppRoute.OfficialBlog { Slug: { } slug } => LoadOfficialAsync(slug),
        AppRoute.MemberBlog { Slug: { } slug } m => LoadMemberAsync(m.Handle, slug),
        BlogCard card => card.MemberHandle is null ? LoadOfficialAsync(card.Slug) : LoadMemberAsync(card.MemberHandle, card.Slug),
        _ => Task.CompletedTask,
    };

    public Task LoadOfficialAsync(string slug) => RunAsync(async () =>
    {
        var post = await _blog.GetOfficialAsync(slug);
        Show(post.Title, post.Author.DisplayName, post.Author.Handle,
            BlogCard.Published(post.Blog?.PublishedAt, post.CreatedAt), post.Blog?.HeroUrl, post.Blog?.HeroAlt,
            BlogCard.TagsOf(post.Blog?.Tags, post.Tags?.Select(t => t.Tag)), post.Markdown, post.Blog?.Slug ?? slug, null, post.Route);
    });

    public Task LoadMemberAsync(string handle, string slug) => RunAsync(async () =>
    {
        var doc = await _blog.GetMemberPostAsync(handle.TrimStart('@'), slug);
        var ownerHandle = doc.Owner?.Handle ?? doc.OwnerHandle ?? handle.TrimStart('@');
        Show(doc.Title, doc.Owner?.DisplayName ?? ownerHandle, ownerHandle,
            BlogCard.Published(doc.Blog?.PublishedAt, doc.CreatedAt), doc.Blog?.HeroUrl, doc.Blog?.HeroAlt,
            BlogCard.TagsOf(doc.Blog?.Tags, doc.Tags?.Select(t => t.Tag)), doc.Markdown, doc.Blog?.Slug ?? slug,
            ownerHandle.ToLowerInvariant(), doc.Route);
    });

    private void Show(string title, string authorName, string authorHandle, DateTimeOffset published, string? heroUrl, string? heroAlt,
        IReadOnlyList<string> tags, string markdown, string slug, string? memberHandle, string route)
    {
        Title = title;
        AuthorName = authorName;
        AuthorHandle = authorHandle;
        PublishedAt = published;
        HeroUrl = heroUrl;
        HeroAlt = heroAlt;
        Markdown = markdown;
        Slug = slug;
        MemberHandle = memberHandle;
        Route = route;
        Tags.Clear();
        foreach (var t in tags) Tags.Add(t);
        Html = BlogHtml.RenderPage(title, Byline, heroUrl, heroAlt, markdown);
        OnPropertyChanged(nameof(Byline));
        OnPropertyChanged(nameof(WebUrl));
        OnPropertyChanged(nameof(RssFeedUrl));
        OnPropertyChanged(nameof(AtomFeedUrl));
    }

    [RelayCommand]
    private Task OpenInBrowserAsync() => _launcher.OpenAsync(WebUrl);

    [RelayCommand]
    private void CopyLink()
    {
        _clipboard.SetText(WebUrl.ToString());
        StatusMessage = "Link copied.";
    }

    [RelayCommand]
    private void CopyRssFeed()
    {
        _clipboard.SetText(RssFeedUrl.ToString());
        StatusMessage = "RSS feed URL copied.";
    }

    [RelayCommand]
    private void CopyAtomFeed()
    {
        _clipboard.SetText(AtomFeedUrl.ToString());
        StatusMessage = "Atom feed URL copied.";
    }

    /// <summary>Back to this blog's index filtered by a tag.</summary>
    [RelayCommand]
    private void OpenTag(string tag) => _navigation.NavigateTo(Pages.Blog,
        IsOfficial ? new AppRoute.OfficialBlog(null, tag) : new AppRoute.MemberBlog(MemberHandle!, null, tag));

    [RelayCommand]
    private void OpenAuthor() => _navigation.NavigateTo(Pages.Profile, AuthorHandle);

    /// <summary>A link clicked inside the post: InterlinedList links open in-app, everything else in the browser.</summary>
    public async Task OpenLinkAsync(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        if (!await _links.TryOpenAsync(uri.ToString())) await _launcher.OpenAsync(uri);
    }
}
