using InterlinedList.Presentation.Messages;

namespace InterlinedList.App.Views.Messages;

public abstract class BookmarksPageBase : ViewModelPage<BookmarksViewModel> { }

/// <summary>Bookmarks (spec §6.6).</summary>
public sealed partial class BookmarksPage : BookmarksPageBase
{
    public BookmarksPage()
    {
        InitializeComponent();
    }
}
