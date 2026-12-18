using InterlinedList.Core.Links;

namespace InterlinedList.Core.Tests;

public sealed class LinkRouterTests
{
    public static TheoryData<string, AppRoute> WebRoutes => new()
    {
        { "/@ada", new AppRoute.Profile("ada") },
        { "/@Ada_Lovelace", new AppRoute.Profile("ada_lovelace") },
        { "/u/ada", new AppRoute.Profile("ada") },
        { "/u/ada/m/m_01J", new AppRoute.MessageThread("m_01J", "ada") },
        { "/@ada/m/m_01J", new AppRoute.MessageThread("m_01J", "ada") },
        { "/@ada/lists/reading-list", new AppRoute.ListBySlug("ada", "reading-list") },
        { "/lists/l_01J", new AppRoute.ListById("l_01J", null) },
        { "/lists/l_01J?row=r_9", new AppRoute.ListById("l_01J", "r_9") },
        { "/@ada/docs/notes", new AppRoute.DocumentBySlug("ada", "notes") },
        { "/docs/doc_01J", new AppRoute.DocumentById("doc_01J") },
        { "/@ada/blog", new AppRoute.MemberBlog("ada", null, null) },
        { "/@ada/blog/first-post", new AppRoute.MemberBlog("ada", "first-post", null) },
        { "/@ada/blog/tags/math", new AppRoute.MemberBlog("ada", null, "math") },
        { "/blog", new AppRoute.OfficialBlog(null, null) },
        { "/blog/launch", new AppRoute.OfficialBlog("launch", null) },
        { "/blog/tags/news", new AppRoute.OfficialBlog(null, "news") },
        { "/tags/rustlang", new AppRoute.Hashtag("rustlang") },
        { "/s/tok123", new AppRoute.ShareLink("tok123") },
        { "/invites/inv456", new AppRoute.Invite("inv456") },
        { "/verify-email?token=abc", new AppRoute.VerifyEmail("abc") },
        { "/reset-password?token=r%2Bs", new AppRoute.ResetPassword("r+s") },
        { "/settings", new AppRoute.Settings("profile") },
        { "/settings/notifications", new AppRoute.Settings("notifications") },
        { "/messages/cv_1", new AppRoute.Conversation("cv_1") },
        { "/search?q=hello+world", new AppRoute.Search("hello world") },
        { "/search", new AppRoute.Search("") },
        { "/", new AppRoute.Page("home") },
        { "/notifications", new AppRoute.Page("notifications") },
        { "/bookmarks", new AppRoute.Page("bookmarks") },
        { "/drafts", new AppRoute.Page("drafts") },
        { "/scheduled", new AppRoute.Page("scheduled") },
        { "/published", new AppRoute.Page("published") },
        { "/lists", new AppRoute.Page("lists") },
        { "/docs", new AppRoute.Page("docs") },
    };

    [Theory]
    [MemberData(nameof(WebRoutes))]
    public void Maps_route_paths(string path, AppRoute expected)
    {
        Assert.Equal(expected, LinkRouter.Parse(path));
    }

    [Theory]
    [MemberData(nameof(WebRoutes))]
    public void Maps_the_same_routes_as_https_urls(string path, AppRoute expected)
    {
        Assert.Equal(expected, LinkRouter.Parse("https://interlinedlist.com" + path));
        Assert.Equal(expected, LinkRouter.Parse("https://www.interlinedlist.com" + path));
    }

    [Fact]
    public void Ignores_surrounding_whitespace_and_trailing_slashes()
    {
        Assert.Equal(new AppRoute.Profile("ada"), LinkRouter.Parse("  https://interlinedlist.com/@ada/  "));
    }

    [Fact]
    public void Unescapes_path_segments()
    {
        Assert.Equal(new AppRoute.Hashtag("café"), LinkRouter.Parse("/tags/caf%C3%A9"));
    }

    [Theory]
    [InlineData("/@ab")]                // handle too short
    [InlineData("/@bad-handle")]        // not a handle character
    [InlineData("/u/a.b")]
    [InlineData("/verify-email")]       // token required
    [InlineData("/reset-password?x=1")]
    [InlineData("/nowhere/at/all")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a link")]
    public void Unknown_or_malformed_paths_are_null(string text)
    {
        Assert.Null(LinkRouter.Parse(text));
    }

    [Fact]
    public void Unknown_paths_on_the_website_open_externally()
    {
        var route = LinkRouter.Parse("https://interlinedlist.com/pricing");
        var external = Assert.IsType<AppRoute.External>(route);
        Assert.Equal("https://interlinedlist.com/pricing", external.Uri.ToString());
    }

    [Theory]
    [InlineData("https://example.com/@ada")]
    [InlineData("http://news.ycombinator.com/item?id=1")]
    [InlineData("https://interlinedlist.com.evil.example/@ada")]
    [InlineData("mailto:ada@example.com")]
    public void Other_sites_are_external(string url)
    {
        var external = Assert.IsType<AppRoute.External>(LinkRouter.Parse(url));
        Assert.Equal(new Uri(url), external.Uri);
    }

    [Fact]
    public void Parses_oauth_callbacks()
    {
        Assert.Equal(new AppRoute.OAuthCallback("github", "c0de", "st+ate", null),
            LinkRouter.Parse("interlinedlist://oauth/github?code=c0de&state=st%2Bate"));
        Assert.Equal(new AppRoute.OAuthCallback("mastodon", null, "s1", "access_denied"),
            LinkRouter.Parse("interlinedlist://oauth/mastodon?error=access_denied&state=s1"));
        Assert.Equal(new AppRoute.OAuthCallback("github", null, null, null),
            LinkRouter.Parse("interlinedlist://oauth/github"));
    }

    [Fact]
    public void Other_app_scheme_links_are_not_routed()
    {
        Assert.Null(LinkRouter.Parse("interlinedlist://somewhere/else"));
    }

    [Fact]
    public void Parse_path_accepts_a_separate_query()
    {
        Assert.Equal(new AppRoute.ListById("l_1", "r_2"), LinkRouter.ParsePath("/lists/l_1", "?row=r_2"));
        Assert.Equal(new AppRoute.Search("x"), LinkRouter.ParsePath("/search", "q=x"));
        // A query inside the path wins.
        Assert.Equal(new AppRoute.Search("inner"), LinkRouter.ParsePath("/search?q=inner", "?q=outer"));
    }

    [Fact]
    public void Query_values_without_equals_are_empty()
    {
        Assert.Equal(new AppRoute.ListById("l_1", ""), LinkRouter.Parse("/lists/l_1?row"));
    }

    [Fact]
    public void Builds_web_urls_from_routes()
    {
        Assert.Equal(new Uri("https://interlinedlist.com/@ada/m/m_1"), LinkRouter.ToWebUrl("/@ada/m/m_1"));
    }
}
