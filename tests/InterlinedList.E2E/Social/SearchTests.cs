using InterlinedList.Core.Links;
using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;

namespace InterlinedList.E2E.Social;

public sealed class SearchTests
{
    private static async Task<(TestApp App, SearchViewModel Vm)> SearchAsync(string query, string type = "messages")
    {
        var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<SearchViewModel>();
        vm.Query = query;
        await vm.SelectTypeCommand.ExecuteAsync(type);
        Assert.Null(vm.ErrorMessage);
        return (app, vm);
    }

    [Fact]
    public async Task Messages_page_with_a_cursor()
    {
        var (app, vm) = await SearchAsync("music");
        await using var _ = app;

        Assert.Equal(SearchViewModel.Limit, vm.Messages.Count);
        Assert.True(vm.CanLoadMore);
        Assert.False(vm.ShowNarrowHint);

        await vm.LoadMoreCommand.ExecuteAsync(null);
        Assert.Equal(30, vm.Messages.Count);
        Assert.False(vm.CanLoadMore);
        Assert.Contains(app.State.RequestsTo("GET", "/v1/search"), r => r.Query.Contains("cursor=c25"));
    }

    [Fact]
    public async Task Message_operators_narrow_the_results()
    {
        var (app, vm) = await SearchAsync("from:@grace #history");
        await using var _ = app;
        Assert.Equal("The first bug was a moth #history", Assert.Single(vm.Messages).Content);

        vm.Query = "has:media";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Single(vm.Messages);

        vm.Query = "\"analytical engine\"";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal("ada", Assert.Single(vm.Messages).Author.Handle);

        vm.OpenMessageCommand.Execute(vm.Messages[0]);
        Assert.Equal(Pages.Thread, app.Navigation.Current);
        Assert.Equal(vm.Messages[0].Id, app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Private_accounts_messages_are_not_found_by_strangers()
    {
        var (app, vm) = await SearchAsync("private");
        await using var _ = app;
        Assert.Empty(vm.Messages);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task People_tab_finds_by_handle_or_name_and_can_follow()
    {
        var (app, vm) = await SearchAsync("hopper", "people");
        await using var _ = app;

        var grace = Assert.Single(vm.People);
        Assert.Equal("@grace", grace.HandleText);
        Assert.True(grace.FollowedBy);
        Assert.Equal("Follow", grace.FollowLabel);
        Assert.False(vm.CanLoadMore);

        await vm.ToggleFollowCommand.ExecuteAsync(grace);
        Assert.Equal("Following", grace.FollowLabel);
        Assert.True(app.State.Social().IsFollowing(app.Server.Ada.Id, app.Server.Grace.Id));

        vm.OpenPersonCommand.Execute(grace);
        Assert.Equal(Pages.Profile, app.Navigation.Current);
        Assert.Equal("grace", app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Tags_tab_matches_tag_text()
    {
        var (app, vm) = await SearchAsync("#hist", "tags");
        await using var _ = app;

        var tag = Assert.Single(vm.Tags);
        Assert.Equal("history", tag.Tag);
        Assert.True(tag.Uses >= 2);

        vm.OpenTagCommand.Execute(tag.Tag);
        Assert.Equal(Pages.Tag, app.Navigation.Current);
        Assert.Equal("history", app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Lists_tab_shows_best_matches_and_asks_to_narrow_the_search()
    {
        var (app, vm) = await SearchAsync("playlist", "lists");
        await using var _ = app;

        Assert.Equal(SearchViewModel.Limit, vm.Lists.Count);
        Assert.True(vm.ShowNarrowHint);
        Assert.False(vm.CanLoadMore);
        Assert.DoesNotContain(app.State.RequestsTo("GET", "/v1/search"), r => r.Query.Contains("cursor="));

        vm.Query = "playlist 7";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal("Music playlist 7", Assert.Single(vm.Lists).Title);
        Assert.False(vm.ShowNarrowHint);

        await vm.OpenListCommand.ExecuteAsync(vm.Lists[0]);
        Assert.Equal(Pages.ListDetail, app.Navigation.Current);
        Assert.Equal(new AppRoute.ListBySlug("ken", "music-playlist-7"), app.Navigation.CurrentParameter);
    }

    [Fact]
    public async Task Documents_tab_finds_titles()
    {
        var (app, vm) = await SearchAsync("compiler", "documents");
        await using var _ = app;

        var doc = Assert.Single(vm.Documents);
        Assert.Equal("Compiler notes", doc.Title);
        Assert.False(vm.ShowNarrowHint);
        await vm.OpenDocumentCommand.ExecuteAsync(doc);
        Assert.Equal(Pages.DocumentEditor, app.Navigation.Current);
    }

    [Fact]
    public async Task Switching_tabs_searches_the_same_query_again()
    {
        var (app, vm) = await SearchAsync("grace");
        await using var _ = app;
        Assert.Empty(vm.People);

        await vm.SelectTypeCommand.ExecuteAsync("people");
        Assert.Equal("people", vm.SelectedType);
        Assert.Single(vm.People);
        Assert.Empty(vm.Messages);
        Assert.Contains(app.State.RequestsTo("GET", "/v1/search"), r => r.Query.Contains("type=people"));
    }

    [Fact]
    public async Task Navigating_with_a_query_searches_and_loads_trending_tags_and_who_to_follow()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        // Trending comes from the Messages fake, which counts tags in posted messages.
        await InterlinedList.E2E.Messages.MessagesKit.PostAsAsync(app, app.Server.Grace, "Listening to #music");
        var vm = app.Get<SearchViewModel>();
        await vm.OnNavigatedToAsync(new AppRoute.Search("unix"));

        Assert.Equal("unix", vm.Query);
        Assert.True(vm.HasSearched);
        Assert.Single(vm.Messages);
        Assert.Equal("music", vm.Trending[0].Tag);
        Assert.Contains(vm.WhoToFollow, p => p.Handle == "ken");
        Assert.DoesNotContain(vm.WhoToFollow, p => p.Handle == "ada");
        Assert.NotEmpty(vm.OperatorsHelp);
    }

    [Fact]
    public async Task Who_to_follow_requests_private_accounts()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        var vm = app.Get<SearchViewModel>();
        await vm.LoadExploreCommand.ExecuteAsync(null);

        var lin = vm.WhoToFollow.Single(p => p.Handle == "lin");
        Assert.Equal("Request to follow", lin.FollowLabel);
        await vm.ToggleFollowCommand.ExecuteAsync(lin);
        Assert.Equal("Requested", lin.FollowLabel);
        Assert.True(app.State.Social().IsRequested(app.Server.Ada.Id, lin.Id));

        await vm.LoadExploreCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.WhoToFollow, p => p.Handle == "lin");
    }
}
