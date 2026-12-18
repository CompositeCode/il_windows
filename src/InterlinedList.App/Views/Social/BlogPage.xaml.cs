using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace InterlinedList.App.Views.Social;

public abstract class BlogPageBase : ViewModelPage<BlogViewModel> { }

/// <summary>The read-only Blog: official and member blogs as cards, with a tag filter (spec §12).</summary>
public sealed partial class BlogPage : BlogPageBase
{
    private bool _syncing;

    public BlogPage()
    {
        InitializeComponent();
        SubscribePanel.Visibility = Ui.Show(ViewModel.ShowSubscribe);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BlogViewModel.Section)) SyncSection();
        };
        SyncSection();
    }

    private void SyncSection()
    {
        _syncing = true;
        Sections.SelectedItem = ViewModel.IsOfficial ? OfficialSection : MemberSection;
        _syncing = false;
    }

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncing) return;
        if (sender.SelectedItem == OfficialSection)
        {
            if (!ViewModel.IsOfficial) ViewModel.ShowOfficialCommand.Execute(null);
        }
        else if (ViewModel.IsOfficial)
        {
            ViewModel.Section = BlogViewModel.Member;
            ViewModel.Posts.Clear();
            ViewModel.AvailableTags.Clear();
            if (ViewModel.MemberHandle.Length > 0) ViewModel.ShowMemberCommand.Execute(null);
        }
    }

    private void OnHandleKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) ViewModel.ShowMemberCommand.Execute(null);
    }

    private void OnTagClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag) ViewModel.FilterByTagCommand.Execute(tag);
    }

    private void OnPostClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BlogCard card) ViewModel.OpenPostCommand.Execute(card);
    }
}
