using InterlinedList.Core.Models;
using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace InterlinedList.App.Views.Social;

public abstract class ProfilePageBase : ViewModelPage<ProfileViewModel> { }

/// <summary>
/// A profile (spec §13): header, follow button, Follows you, More actions (mute, block, report),
/// Pivot tabs, and on my own profile Edit profile and follow requests.
/// </summary>
public sealed partial class ProfilePage : ProfilePageBase
{
    private bool _syncing;

    public ProfilePage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProfileViewModel.SelectedTab):
                    ShowTab();
                    break;
                case nameof(ProfileViewModel.Profile):
                    SyncRequestsTab();
                    break;
            }
        };
        SyncRequestsTab();
        ShowTab();
    }

    /// <summary>Follow requests are only on my own profile.</summary>
    private void SyncRequestsTab()
    {
        var has = TabsPivot.Items.Contains(RequestsTab);
        _syncing = true;
        if (ViewModel.IsMe && !has) TabsPivot.Items.Add(RequestsTab);
        else if (!ViewModel.IsMe && has) TabsPivot.Items.Remove(RequestsTab);
        _syncing = false;
    }

    private void ShowTab()
    {
        var tab = ViewModel.SelectedTab;
        _syncing = true;
        TabsPivot.SelectedItem = TabsPivot.Items.OfType<PivotItem>().FirstOrDefault(i => (string)i.Tag == tab);
        _syncing = false;
        MessagesList.Visibility = Ui.Show(tab is ProfileViewModel.TabPosts or ProfileViewModel.TabReplies or ProfileViewModel.TabMedia or ProfileViewModel.TabDug);
        PeopleList.Visibility = Ui.Show(tab is ProfileViewModel.TabFollowers or ProfileViewModel.TabFollowing);
        ListsList.Visibility = Ui.Show(tab == ProfileViewModel.TabLists);
        DocumentsList.Visibility = Ui.Show(tab == ProfileViewModel.TabDocuments);
        BlogList.Visibility = Ui.Show(tab == ProfileViewModel.TabBlog);
        RequestsPanel.Visibility = Ui.Show(tab == ProfileViewModel.TabRequests);
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || TabsPivot.SelectedItem is not PivotItem { Tag: string tab } || tab == ViewModel.SelectedTab) return;
        ViewModel.SelectTabCommand.Execute(tab);
    }

    // ── More actions ──

    private void OnMoreOpening(object? sender, object e)
    {
        MuteItem.Text = ViewModel.IsMuting ? "Unmute" : "Mute";
        BlockItem.Text = ViewModel.IsBlocking ? "Unblock" : "Block";
    }

    private void OnReportClick(object sender, RoutedEventArgs e)
    {
        ReportReasonBox.SelectedItem = ViewModel.ReportReasons.FirstOrDefault(r => r.Value == ViewModel.ReportReason);
        FlyoutBase.ShowAttachedFlyout(MoreButton);
    }

    private void OnReportReasonChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReportReasonBox.SelectedItem is FilterOption { Value: { } reason }) ViewModel.ReportReason = reason;
    }

    private async void OnSendReportClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.ReportCommand.ExecuteAsync(null);
        if (!ViewModel.HasError) ReportFlyout.Hide();
    }

    // ── Lists ──

    private void OnMessageClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Message m) ViewModel.OpenMessageCommand.Execute(m);
    }

    private void OnPersonClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PersonItem p) ViewModel.OpenPersonCommand.Execute(p);
    }

    private void OnListClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is List l) ViewModel.OpenListCommand.Execute(l);
    }

    private void OnDocumentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DocumentMeta d) ViewModel.OpenDocumentCommand.Execute(d);
    }

    private void OnBlogPostClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BlogCard c) ViewModel.OpenBlogPostCommand.Execute(c);
    }

    private void OnPersonFollowClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.TogglePersonFollowCommand.Execute(p);
    }

    /// <summary>"Remove" only on my own Followers tab.</summary>
    private void OnRemoveFollowerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is UIElement element)
            element.Visibility = Ui.Show(ViewModel.IsMe && ViewModel.SelectedTab == ProfileViewModel.TabFollowers);
    }

    private void OnRemoveFollowerClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.RemoveFollowerCommand.Execute(p);
    }

    private void OnApproveClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.ApproveRequestCommand.Execute(p);
    }

    private void OnRejectClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.RejectRequestCommand.Execute(p);
    }

    private void OnCancelRequestClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<PersonItem>(sender) is { } p) ViewModel.CancelRequestCommand.Execute(p);
    }
}
