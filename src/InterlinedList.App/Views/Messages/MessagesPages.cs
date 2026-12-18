using InterlinedList.App.Views.Messages;
using InterlinedList.Presentation.Services;

namespace InterlinedList.App.Views;

public static partial class PageRegistry
{
    static partial void RegisterMessages(Dictionary<string, Type> map)
    {
        map[Pages.Home] = typeof(HomePage);
        map[Pages.Compose] = typeof(ComposePage);
        map[Pages.Drafts] = typeof(DraftsPage);
        map[Pages.Scheduled] = typeof(ScheduledPage);
        map[Pages.Bookmarks] = typeof(BookmarksPage);
        map[Pages.Thread] = typeof(ThreadPage);
        map[Pages.Tag] = typeof(TagPage);
    }
}
