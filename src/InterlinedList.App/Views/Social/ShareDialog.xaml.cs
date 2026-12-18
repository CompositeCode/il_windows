using System.ComponentModel;
using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Social;

/// <summary>
/// The shared Share dialog (spec §7.9, §8.7, §11), shown by <c>ShareDialogService</c> with a loaded
/// <see cref="ShareViewModel"/>. Role, expiry and watch-mode selections are synced in code-behind.
/// </summary>
public sealed partial class ShareDialog : ContentDialog
{
    private bool _syncing;

    public ShareDialog(ShareViewModel vm)
    {
        ViewModel = vm;
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
        SyncSelections();
    }

    public ShareViewModel ViewModel { get; }

    public string DialogTitle => $"Share “{ViewModel.Title}”";

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShareViewModel.MyRole) or nameof(ShareViewModel.InviteRole) or nameof(ShareViewModel.LinkRole)
            or nameof(ShareViewModel.LinkExpiry) or nameof(ShareViewModel.WatchMode))
            DispatcherQueue.TryEnqueue(SyncSelections);
    }

    private void SyncSelections()
    {
        _syncing = true;
        InviteRoleBox.SelectedItem = ViewModel.InviteRoleOptions.FirstOrDefault(o => o.Value == ViewModel.InviteRole);
        LinkRoleBox.SelectedItem = ViewModel.LinkRoleOptions.FirstOrDefault(o => o.Value == ViewModel.LinkRole);
        LinkExpiryBox.SelectedItem = ViewModel.ExpiryOptions.FirstOrDefault(o => o.Value == ViewModel.LinkExpiry);
        WatchModeBox.SelectedItem = ViewModel.WatchModeOptions.FirstOrDefault(o => o.Value == ViewModel.WatchMode);
        _syncing = false;
    }

    private void OnInviteRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && InviteRoleBox.SelectedItem is FilterOption { Value: { } v }) ViewModel.InviteRole = v;
    }

    private void OnLinkRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && LinkRoleBox.SelectedItem is FilterOption { Value: { } v }) ViewModel.LinkRole = v;
    }

    private void OnLinkExpiryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && LinkExpiryBox.SelectedItem is FilterOption { Value: { } v }) ViewModel.LinkExpiry = v;
    }

    private void OnWatchModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && WatchModeBox.SelectedItem is FilterOption { Value: { } v }) ViewModel.WatchMode = v;
    }

    // ── Grants ──

    private void OnGrantRoleLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox box && box.Tag is GrantItem grant)
        {
            box.Tag = null; // suppress the change event while selecting the current role
            box.SelectedItem = grant.RoleOptions.FirstOrDefault(o => o.Value == grant.Role);
            box.Tag = grant;
        }
    }

    private async void OnGrantRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { Tag: GrantItem grant } box && box.SelectedItem is FilterOption { Value: { } role } && role != grant.Role)
        {
            await ViewModel.ChangeRoleAsync(grant, role);
            if (grant.Role != role) // refused or failed: show the role it still has
                box.SelectedItem = grant.RoleOptions.FirstOrDefault(o => o.Value == grant.Role);
        }
    }

    private void OnRevokeGrantClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<GrantItem>(sender) is { } grant) ViewModel.RevokeGrantCommand.Execute(grant);
    }

    private void OnRevokeInviteClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<InviteItem>(sender) is { } invite) ViewModel.RevokeInviteCommand.Execute(invite);
    }

    private void OnRevokeLinkClick(object sender, RoutedEventArgs e)
    {
        if (Ui.ItemOf<LinkItem>(sender) is { } link) ViewModel.RevokeLinkCommand.Execute(link);
    }
}
