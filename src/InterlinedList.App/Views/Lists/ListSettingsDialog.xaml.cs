using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>List settings (spec §8.6): title, description, folder, parent and visibility.</summary>
public sealed partial class ListSettingsDialog : ContentDialog
{
    public ListSettingsDialog(ListSettingsViewModel settings)
    {
        Settings = settings;
        InitializeComponent();
        foreach (var v in ListSettingsViewModel.Visibilities) VisibilityBox.Items.Add(v);
        VisibilityBox.SelectedItem = ListSettingsViewModel.Visibilities.FirstOrDefault(v => v.Id == settings.Visibility) ?? ListSettingsViewModel.Visibilities[0];
        Loaded += (_, _) =>
        {
            FolderBox.SelectedItem = settings.Folders.FirstOrDefault(f => f.Id == settings.FolderId);
            ParentBox.SelectedItem = settings.Parents.FirstOrDefault(p => p.Id == settings.ParentListId);
        };
    }

    public ListSettingsViewModel Settings { get; }

    private void OnVisibilityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VisibilityBox.SelectedItem is Choice { Id: { } v }) Settings.Visibility = v;
    }

    private void OnFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderBox.SelectedItem is Choice c) Settings.FolderId = c.Id;
    }

    private void OnParentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ParentBox.SelectedItem is Choice c) Settings.ParentListId = c.Id;
    }
}
