using InterlinedList.App.Views.Lists;
using InterlinedList.Presentation.Services;

namespace InterlinedList.App.Views;

/// <summary>Lists (spec §8) and Create from… (§9) pages.</summary>
public static partial class PageRegistry
{
    static partial void RegisterLists(Dictionary<string, Type> map)
    {
        map[Pages.Lists] = typeof(ListsPage);
        map[Pages.ListDetail] = typeof(ListDetailPage);
        map[Pages.CreateFrom] = typeof(CreateFromPage);
    }
}
