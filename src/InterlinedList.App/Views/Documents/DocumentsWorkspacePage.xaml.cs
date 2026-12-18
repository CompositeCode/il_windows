using InterlinedList.Api.Clients;
using InterlinedList.App.Services;
using InterlinedList.Presentation.Documents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace InterlinedList.App.Views.Documents;

public abstract class DocumentsWorkspacePageBase : ViewModelPage<DocumentsWorkspaceViewModel> { }

/// <summary>The Documents workspace: folder tree, tabs, search and the document list (spec §7.1).</summary>
public sealed partial class DocumentsWorkspacePage : DocumentsWorkspacePageBase
{
    private const string DocumentFormat = "application/x-interlinedlist-document";

    public DocumentsWorkspacePage()
    {
        InitializeComponent();
        ViewModel.NewDocumentRequested += async (_, vm) => await ShowDialogAsync(new NewDocumentDialog(vm));
        ViewModel.PublishRequested += async (_, vm) => await ShowDialogAsync(new PublishDialog(vm));
        ViewModel.OpenInNewWindowRequested += (_, id) => DocumentWindows.Open(id);
    }

    public static GridLength TreeWidth(bool showsFolders) => showsFolders ? new GridLength(260) : new GridLength(0);

    public static string PublishLabel(bool isBlog) => isBlog ? "Blog post" : "Publish…";

    private static DialogService Dialogs => (DialogService)App.Services.GetRequiredService<InterlinedList.Presentation.Services.IDialogService>();

    private static async Task ShowDialogAsync(ContentDialog dialog) => await Dialogs.ShowAsync(dialog);

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.Tag as T;

    // ── Tabs, search, folders ──

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var scope = sender.SelectedItem?.Tag as string ?? DocumentScopes.Mine;
        var tab = ViewModel.Tabs.FirstOrDefault(t => t.Scope == scope);
        if (tab is not null && tab != ViewModel.SelectedTab) ViewModel.SelectedTab = tab;
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        ViewModel.SearchCommand.Execute(null);

    private void OnAllFoldersClick(object sender, RoutedEventArgs e)
    {
        FolderTree.SelectedNode = null;
        ViewModel.SelectedFolder = null;
    }

    private void OnFolderInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNodeViewModel folder) ViewModel.SelectedFolder = folder;
    }

    private void OnNewFolderClick(object sender, RoutedEventArgs e) => ViewModel.NewFolderCommand.Execute(null);

    private void OnAddSubfolderClick(object sender, RoutedEventArgs e) => ViewModel.NewFolderCommand.Execute(Item<FolderNodeViewModel>(sender));

    private void OnRenameFolderClick(object sender, RoutedEventArgs e) => ViewModel.RenameFolderCommand.Execute(Item<FolderNodeViewModel>(sender));

    private void OnShareFolderClick(object sender, RoutedEventArgs e) => ViewModel.ShareFolderCommand.Execute(Item<FolderNodeViewModel>(sender));

    private void OnExportFolderClick(object sender, RoutedEventArgs e) => ViewModel.ExportFolderCommand.Execute(Item<FolderNodeViewModel>(sender));

    private void OnDeleteFolderClick(object sender, RoutedEventArgs e) => ViewModel.DeleteFolderCommand.Execute(Item<FolderNodeViewModel>(sender));

    private async void OnMoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (Item<FolderNodeViewModel>(sender) is not { } folder) return;
        var excluded = folder.SelfAndDescendants().Select(f => f.Id).ToHashSet();
        var options = ViewModel.FolderOptions().Where(o => o.Id is null || !excluded.Contains(o.Id)).ToList();
        if (await PickFolderAsync($"Move “{folder.Name}” to", options, folder.ParentId) is { } choice)
            await ViewModel.MoveFolderAsync(folder, choice.Id);
    }

    /// <summary>Dragging a folder in the tree moves it under its new parent.</summary>
    private async void OnFolderDragCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
    {
        if (args.DropResult != DataPackageOperation.Move) return;
        if (args.Items.FirstOrDefault() is not FolderNodeViewModel folder) return;
        var parent = args.NewParentItem as FolderNodeViewModel;
        await ViewModel.MoveFolderAsync(folder, parent?.Id); // reloads the tree either way
    }

    // ── Dragging documents onto folders ──

    private void OnDocumentDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not DocumentItemViewModel item || item.InTrash)
        {
            e.Cancel = true;
            return;
        }
        e.Data.SetData(DocumentFormat, item.Id);
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnFolderDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(DocumentFormat)) e.AcceptedOperation = DataPackageOperation.Move;
    }

    private void OnRootDragOver(object sender, DragEventArgs e) => OnFolderDragOver(sender, e);

    private async void OnFolderDrop(object sender, DragEventArgs e)
    {
        if (Item<FolderNodeViewModel>(sender) is not { } folder) return;
        await DropDocumentAsync(e, folder.Id);
    }

    private async void OnRootDrop(object sender, DragEventArgs e) => await DropDocumentAsync(e, null);

    private async Task DropDocumentAsync(DragEventArgs e, string? folderId)
    {
        if (!e.DataView.Contains(DocumentFormat)) return;
        e.Handled = true;
        var id = await e.DataView.GetDataAsync(DocumentFormat) as string;
        if (ViewModel.Documents.FirstOrDefault(d => d.Id == id) is { } item)
            await ViewModel.MoveDocumentAsync(item, folderId);
    }

    // ── Documents ──

    private void OnDocumentClick(object sender, ItemClickEventArgs e) =>
        ViewModel.OpenCommand.Execute(e.ClickedItem as DocumentItemViewModel);

    private void OnOpenClick(object sender, RoutedEventArgs e) => ViewModel.OpenCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnOpenInNewWindowClick(object sender, RoutedEventArgs e) => ViewModel.OpenInNewWindowCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnRenameDocumentClick(object sender, RoutedEventArgs e) => ViewModel.RenameDocumentCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnShareDocumentClick(object sender, RoutedEventArgs e) => ViewModel.ShareDocumentCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnCreateFromClick(object sender, RoutedEventArgs e) => ViewModel.CreateFromCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnPublishClick(object sender, RoutedEventArgs e) => ViewModel.PublishCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnRestoreClick(object sender, RoutedEventArgs e) => ViewModel.RestoreDocumentCommand.Execute(Item<DocumentItemViewModel>(sender));

    private void OnDeleteDocumentClick(object sender, RoutedEventArgs e) => ViewModel.DeleteDocumentCommand.Execute(Item<DocumentItemViewModel>(sender));

    private async void OnVisibilityPrivateClick(object sender, RoutedEventArgs e) => await SetVisibilityAsync(sender, DocumentVisibility.Private);

    private async void OnVisibilityLinkClick(object sender, RoutedEventArgs e) => await SetVisibilityAsync(sender, DocumentVisibility.Link);

    private async void OnVisibilityPublicClick(object sender, RoutedEventArgs e) => await SetVisibilityAsync(sender, DocumentVisibility.Public);

    private async Task SetVisibilityAsync(object sender, string visibility)
    {
        if (Item<DocumentItemViewModel>(sender) is { } item) await ViewModel.SetVisibilityAsync(item, visibility);
    }

    private async void OnExportMarkdownClick(object sender, RoutedEventArgs e) => await ExportAsync(sender, ExportFormats.Markdown);

    private async void OnExportHtmlClick(object sender, RoutedEventArgs e) => await ExportAsync(sender, ExportFormats.Html);

    private async void OnExportPdfClick(object sender, RoutedEventArgs e) => await ExportAsync(sender, ExportFormats.Pdf);

    private async Task ExportAsync(object sender, string format)
    {
        if (Item<DocumentItemViewModel>(sender) is { } item) await ViewModel.ExportDocumentAsync(item, format);
    }

    private async void OnMoveDocumentClick(object sender, RoutedEventArgs e)
    {
        if (Item<DocumentItemViewModel>(sender) is not { } item) return;
        if (!ViewModel.AllFolders().Any()) await ViewModel.RefreshAsync();
        if (await PickFolderAsync($"Move “{item.Title}” to", ViewModel.FolderOptions().ToList(), item.FolderId) is { } choice)
            await ViewModel.MoveDocumentAsync(item, choice.Id);
    }

    /// <summary>A folder picker (top level first); null when cancelled.</summary>
    private static async Task<FolderOption?> PickFolderAsync(string title, IReadOnlyList<FolderOption> folders, string? current)
    {
        var options = new List<FolderOption> { new(null, "Top level") };
        options.AddRange(folders);
        var picker = new ComboBox
        {
            ItemsSource = options,
            SelectedItem = options.FirstOrDefault(o => o.Id == current) ?? options[0],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = "Folder",
        };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = picker,
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? picker.SelectedItem as FolderOption : null;
    }
}

/// <summary>"Open in new window": a window with its own frame on the editor page (spec §4.3).</summary>
internal static class DocumentWindows
{
    public static void Open(string documentId)
    {
        var frame = new Frame();
        var window = new Window { Content = frame, Title = "InterlinedList" };
        frame.Navigate(typeof(DocumentEditorPage), documentId);
        // Closing the window leaves the page, so it stops tracking the document and removes our caret.
        window.Closed += (_, _) => (frame.Content as DocumentEditorPage)?.Leave();
        window.Activate();
    }
}
