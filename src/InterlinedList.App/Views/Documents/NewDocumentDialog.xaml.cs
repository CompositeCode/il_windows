using InterlinedList.Presentation.Documents;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Documents;

/// <summary>New document: Title, Folder, Visibility, Start from (spec §7.2).</summary>
public sealed partial class NewDocumentDialog : ContentDialog
{
    public NewDocumentDialog(NewDocumentViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Opened += (_, _) => TitleBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    public NewDocumentViewModel ViewModel { get; }

    private void OnFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderBox.SelectedItem is FolderOption option) ViewModel.Folder = option;
    }

    private void OnVisibilityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VisibilityBox.SelectedItem is VisibilityOption option) ViewModel.Visibility = option;
    }

    private void OnTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TemplateBox.SelectedItem is TemplateOption option) ViewModel.StartFrom = option;
    }

    private async void OnCreateClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Stay open until the document exists (or show why not).
        var deferral = args.GetDeferral();
        try
        {
            await ViewModel.CreateCommand.ExecuteAsync(null);
            args.Cancel = ViewModel.Created is null;
        }
        finally
        {
            deferral.Complete();
        }
    }
}
