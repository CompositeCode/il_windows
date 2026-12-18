using InterlinedList.Core.Models;
using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

public abstract class TagPageBase : ViewModelPage<TagViewModel> { }

/// <summary>A hashtag page (spec §6.1) with Follow tag, followed tags and trending tags.</summary>
public sealed partial class TagPage : TagPageBase
{
    public TagPage()
    {
        InitializeComponent();
    }

    private void OnTagClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string tag) ViewModel.OpenTagCommand.Execute(tag);
    }

    private void OnTrendingClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TrendingTagsDataItem tag) ViewModel.OpenTagCommand.Execute(tag.Tag);
    }
}
