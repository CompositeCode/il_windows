using InterlinedList.Core.Links;

namespace InterlinedList.Presentation.Services;

/// <summary>Opens <see cref="AppRoute"/>s in-app (spec §4.4); unknown links go to the browser.</summary>
public sealed class LinkNavigator(INavigationService navigation, ILauncher launcher)
{
    /// <summary>Handlers registered by features (e.g. share links, OAuth callbacks).</summary>
    private readonly List<Func<AppRoute, Task<bool>>> _handlers = new();

    public void Register(Func<AppRoute, Task<bool>> handler) => _handlers.Add(handler);

    public async Task<bool> TryOpenAsync(string link)
    {
        var route = LinkRouter.Parse(link);
        if (route is null) return false;
        return await OpenAsync(route);
    }

    public async Task<bool> OpenAsync(AppRoute route)
    {
        foreach (var handler in _handlers)
            if (await handler(route)) return true;

        switch (route)
        {
            case AppRoute.MessageThread m: navigation.NavigateTo(Pages.Thread, m.MessageId); return true;
            case AppRoute.Profile p: navigation.NavigateTo(Pages.Profile, p.Handle); return true;
            case AppRoute.ListById l: navigation.NavigateTo(Pages.ListDetail, l); return true;
            case AppRoute.ListBySlug l: navigation.NavigateTo(Pages.ListDetail, l); return true;
            case AppRoute.DocumentById d: navigation.NavigateTo(Pages.DocumentEditor, d); return true;
            case AppRoute.DocumentBySlug d: navigation.NavigateTo(Pages.DocumentEditor, d); return true;
            case AppRoute.MemberBlog b: navigation.NavigateTo(b.Slug is null ? Pages.Blog : Pages.BlogPost, b); return true;
            case AppRoute.OfficialBlog b: navigation.NavigateTo(b.Slug is null ? Pages.Blog : Pages.BlogPost, b); return true;
            case AppRoute.Hashtag t: navigation.NavigateTo(Pages.Tag, t.Name); return true;
            case AppRoute.Settings s: navigation.NavigateTo(Pages.Settings, s.Section); return true;
            case AppRoute.Search s: navigation.NavigateTo(Pages.Search, s.Query); return true;
            case AppRoute.Page p:
                var page = p.Name switch
                {
                    "notifications" => Pages.Notifications,
                    "bookmarks" => Pages.Bookmarks,
                    "drafts" => Pages.Drafts,
                    "scheduled" => Pages.Scheduled,
                    "lists" => Pages.Lists,
                    "docs" => Pages.Documents,
                    _ => Pages.Home,
                };
                navigation.NavigateTo(page);
                return true;
            case AppRoute.External e:
                await launcher.OpenAsync(e.Uri);
                return true;
            default:
                return false;
        }
    }
}
