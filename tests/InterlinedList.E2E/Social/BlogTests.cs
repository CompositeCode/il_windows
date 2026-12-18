using InterlinedList.Core.Links;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;

namespace InterlinedList.E2E.Social;

public sealed class BlogTests
{
    private static async Task<(TestApp App, BlogViewModel Vm)> OpenBlogAsync(object? parameter = null)
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<BlogViewModel>();
        await vm.OnNavigatedToAsync(parameter);
        return (app, vm);
    }

    [Fact]
    public async Task Official_blog_shows_cards_newest_first()
    {
        var (app, vm) = await OpenBlogAsync();
        await using var _ = app;

        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.IsOfficial);
        Assert.Equal("InterlinedList Blog", vm.Heading);
        Assert.Equal(["Introducing lists", "Documents that think", "Our privacy promise"], vm.Posts.Select(p => p.Title));
        var first = vm.Posts[0];
        Assert.Equal("https://cdn.interlinedlist.com/blog/lists.png", first.HeroUrl);
        Assert.Equal("A table of books with ratings", first.HeroAlt);
        Assert.Equal("The InterlinedList team", first.AuthorName);
        Assert.Equal(["product", "lists"], first.Tags);
        Assert.Equal("Structured lists with fields, views and sharing.", first.Excerpt);
        Assert.Contains("privacy", vm.AvailableTags);
        Assert.Contains("official=true", Assert.Single(app.State.RequestsTo("GET", "/v1/blog")).Query);
    }

    [Fact]
    public async Task Official_blog_tag_filter_is_server_side()
    {
        var (app, vm) = await OpenBlogAsync();
        await using var _ = app;

        await vm.FilterByTagCommand.ExecuteAsync("product");
        Assert.True(vm.HasTag);
        Assert.Equal(["Introducing lists", "Documents that think"], vm.Posts.Select(p => p.Title));
        Assert.Contains(app.State.RequestsTo("GET", "/v1/blog"), r => r.Query.Contains("tag=product"));

        await vm.ClearTagCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Posts.Count);
        Assert.False(vm.HasTag);
    }

    [Fact]
    public async Task A_blog_tag_link_opens_the_filtered_index()
    {
        var (app, vm) = await OpenBlogAsync(LinkRouter.Parse("https://interlinedlist.com/blog/tags/privacy"));
        await using var _ = app;

        Assert.Equal("privacy", vm.Tag);
        Assert.Equal("Our privacy promise", Assert.Single(vm.Posts).Title);
    }

    [Fact]
    public async Task Member_blog_by_handle_filters_by_tag_on_the_server()
    {
        var (app, vm) = await OpenBlogAsync();
        await using var _ = app;

        vm.MemberHandle = "@grace";
        await vm.ShowMemberCommand.ExecuteAsync(null);
        Assert.True(vm.IsMember);
        Assert.Equal("Grace Hopper's blog", vm.Heading);
        Assert.Equal(["The first bug", "Why COBOL", "Nanoseconds"], vm.Posts.Select(p => p.Title));
        Assert.All(vm.Posts, p => Assert.Equal("grace", p.MemberHandle));
        Assert.Equal("A moth taped into a logbook", vm.Posts[0].HeroAlt);

        await vm.FilterByTagCommand.ExecuteAsync("history");
        Assert.Equal(["The first bug", "Why COBOL"], vm.Posts.Select(p => p.Title));
        var request = app.State.RequestsTo("GET", "/v1/users/").Last(r => r.Path.EndsWith("/blog"));
        Assert.Contains("tag=history", request.Query);
        Assert.Equal(app.Server.Grace.Id, request.Path.Split('/')[3]);
    }

    [Fact]
    public async Task Opening_a_card_navigates_to_the_post()
    {
        var (app, vm) = await OpenBlogAsync(new AppRoute.MemberBlog("grace", null, null));
        await using var _ = app;

        vm.OpenPostCommand.Execute(vm.Posts[0]);
        Assert.Equal(Pages.BlogPost, app.Navigation.Current);
        Assert.Equal(new AppRoute.MemberBlog("grace", "the-first-bug", null), app.Navigation.CurrentParameter);

        vm.OpenAuthorCommand.Execute(vm.Posts[0]);
        Assert.Equal(Pages.Profile, app.Navigation.Current);
        Assert.Equal("grace", app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Official_post_renders_sanitised_html_with_hero_and_alt_text()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<BlogPostViewModel>();
        await vm.OnNavigatedToAsync(new AppRoute.OfficialBlog("introducing-lists", null));

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Introducing lists", vm.Title);
        Assert.True(vm.IsOfficial);
        Assert.Contains("<h2", vm.Html);
        Assert.Contains("<strong>anything</strong>", vm.Html);
        Assert.Contains("<img src=\"https://cdn.interlinedlist.com/blog/lists.png\" alt=\"A table of books with ratings\">", vm.Html);
        Assert.Contains("href=\"https://interlinedlist.com/help/lists\"", vm.Html);
        Assert.DoesNotContain("<script", vm.Html);
        Assert.DoesNotContain("javascript:", vm.Html);
        Assert.Contains("prefers-color-scheme: dark", vm.Html);
        Assert.Contains("Content-Security-Policy", vm.Html);
        Assert.Equal(["product", "lists"], vm.Tags);
    }

    [Fact]
    public async Task Post_reader_copies_link_and_feed_urls_and_opens_in_browser()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<BlogPostViewModel>();
        await vm.OnNavigatedToAsync(new AppRoute.MemberBlog("grace", "the-first-bug", null));
        Assert.Equal("The first bug", vm.Title);
        Assert.Equal("Grace Hopper", vm.AuthorName);
        Assert.Contains("A moth taped into a logbook", vm.Html);

        vm.CopyLinkCommand.Execute(null);
        Assert.Equal("https://interlinedlist.com/@grace/blog/the-first-bug", app.Clipboard.Text);
        vm.CopyRssFeedCommand.Execute(null);
        Assert.Equal("https://interlinedlist.com/@grace/blog/rss.xml", app.Clipboard.Text);
        vm.CopyAtomFeedCommand.Execute(null);
        Assert.Equal("https://interlinedlist.com/@grace/blog/rss.xml?format=atom", app.Clipboard.Text);
        await vm.OpenInBrowserCommand.ExecuteAsync(null);
        Assert.Equal("https://interlinedlist.com/@grace/blog/the-first-bug", Assert.Single(app.Launcher.Opened).ToString());

        vm.OpenTagCommand.Execute("history");
        Assert.Equal(Pages.Blog, app.Navigation.Current);
        Assert.Equal(new AppRoute.MemberBlog("grace", null, "history"), app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Official_feed_url_is_the_site_blog_feed()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<BlogPostViewModel>();
        await vm.OnNavigatedToAsync(new AppRoute.OfficialBlog("our-privacy-promise", null));

        vm.CopyRssFeedCommand.Execute(null);
        Assert.Equal("https://interlinedlist.com/blog/rss.xml", app.Clipboard.Text);
        vm.CopyAtomFeedCommand.Execute(null);
        Assert.Equal("https://interlinedlist.com/blog/rss.xml?format=atom", app.Clipboard.Text);
    }

    [Fact]
    public async Task Links_inside_a_post_open_in_app_or_in_the_browser()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<BlogPostViewModel>();

        await vm.OpenLinkAsync(new Uri("https://interlinedlist.com/@grace"));
        Assert.Equal(Pages.Profile, app.Navigation.Current);
        await vm.OpenLinkAsync(new Uri("https://example.org/page"));
        Assert.Equal("https://example.org/page", Assert.Single(app.Launcher.Opened).ToString());
        await vm.OpenLinkAsync(new Uri("file:///c:/windows/system32"));
        Assert.Single(app.Launcher.Opened);
    }

    [Fact]
    public async Task Subscribe_by_email_is_double_opt_in()
    {
        var (app, vm) = await OpenBlogAsync(new AppRoute.MemberBlog("grace", null, null));
        await using var _ = app;
        Assert.True(vm.ShowSubscribe);

        vm.SubscribeEmail = "not an email";
        await vm.SubscribeCommand.ExecuteAsync(null);
        Assert.Equal("Enter an email address.", vm.SubscribeMessage);
        Assert.Empty(app.State.RequestsTo("POST", "/v1/blog/subscribe"));

        vm.SubscribeEmail = "reader@example.com";
        await vm.SubscribeCommand.ExecuteAsync(null);
        Assert.Equal("Check reader@example.com to confirm your subscription.", vm.SubscribeMessage);
        Assert.Contains(("reader@example.com", "grace"), app.State.Social().BlogSubscriptions);
    }
}
