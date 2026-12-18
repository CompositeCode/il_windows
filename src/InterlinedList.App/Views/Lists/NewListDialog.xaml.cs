using InterlinedList.Core.Models;
using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>The New list wizard (spec §8.2).</summary>
public sealed partial class NewListDialog : ContentDialog
{
    public NewListDialog(NewListWizardViewModel wizard)
    {
        Wizard = wizard;
        InitializeComponent();
        VisibilityBox.SelectedIndex = 0;
        FolderBox.SelectedIndex = 0;
        ParentBox.SelectedIndex = 0;
    }

    public NewListWizardViewModel Wizard { get; }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        Wizard.Tab = Tabs.SelectedIndex switch
        {
            1 => NewListTab.FromTemplate,
            2 => NewListTab.DescribeIt,
            3 => NewListTab.GitHub,
            _ => NewListTab.BuildFields,
        };
        if (Wizard.Tab == NewListTab.GitHub && Wizard.GitHubRepos.Count == 0) _ = Wizard.LoadGitHubAsync();
    }

    private void OnVisibilityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VisibilityBox.SelectedItem is Choice c && c.Id is { } v) Wizard.Visibility = v;
    }

    private void OnFolderChanged(object sender, SelectionChangedEventArgs e) =>
        Wizard.FolderId = (FolderBox.SelectedItem as Choice)?.Id;

    private void OnParentChanged(object sender, SelectionChangedEventArgs e) =>
        Wizard.ParentListId = (ParentBox.SelectedItem as Choice)?.Id;

    private void OnOrgChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.FirstOrDefault() is GitHubOrg org) Wizard.GitHubOrg = org.Login;
    }

    private static FieldEditorViewModel? FieldOf(object sender) => (sender as FrameworkElement)?.DataContext as FieldEditorViewModel;

    private void OnFieldUpClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) Wizard.MoveFieldUp(f);
    }

    private void OnFieldDownClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) Wizard.MoveFieldDown(f);
    }

    private void OnFieldRemoveClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) Wizard.RemoveField(f);
    }

    /// <summary>Creates the list; keeps the dialog open when it can't.</summary>
    private async void OnCreateClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var list = await Wizard.CreateAsync();
            args.Cancel = list is null;
        }
        finally
        {
            deferral.Complete();
        }
    }
}
