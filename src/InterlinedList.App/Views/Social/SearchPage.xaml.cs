using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Social;

public abstract class SearchPageBase : ViewModelPage<SearchViewModel> { }

/// <summary>Search (spec §13): messages, people, tags, lists and documents tabs, plus trending tags and who to follow.</summary>
public sealed partial class SearchPage : SearchPageBase
{
    private bool _syncing;

    public SearchPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchViewModel.SelectedType)) ShowTab();
        };
        ShowTab();
    }

    private void ShowTab()
    {
        var type = ViewModel.SelectedType;
        _syncing = true;
        Tabs.SelectedItem = Tabs.Items.FirstOrDefault(i => (string)i.Tag == type);
        _syncing = false;
        MessagesList.Visibility = Ui.Show(type == "messages");
        PeopleList.Visibility = Ui.Show(type == "people");
        TagsList.Visibility = Ui.Show(type == "tags");
        ListsList.Visibility = Ui.Show(type == "lists");
        DocumentsList.Visibility = Ui.Show(type == "documents");
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_syncing && sender.SelectedItem?.Tag is string type) ViewModel.SelectTypeCommand.Execute(type);
    }

    private void OnQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        ViewModel.Query = args.QueryText;
        ViewModel.SearchCommand.Execute(null);
    }

    private void OnMessageClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Message m) ViewModel.OpenMessageCommand.Execute(m);
    }

    private void OnPersonClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonItem p) ViewModel.OpenPersonCommand.Execute(p);
    }

    private void OnFollowClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.ToggleFollowCommand.Execute(p);
    }

    private void OnTagClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchTag t) ViewModel.OpenTagCommand.Execute(t.Tag);
    }

    private void OnTrendingClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag) ViewModel.OpenTagCommand.Execute(tag);
    }

    private void OnListClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is List l) ViewModel.OpenListCommand.Execute(l);
    }

    private void OnDocumentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DocumentMeta d) ViewModel.OpenDocumentCommand.Execute(d);
    }
}
