using System.Collections.Specialized;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace InterlinedList.App.Views.Lists;

public abstract class ListsPageBase : ViewModelPage<ListsWorkspaceViewModel> { }

/// <summary>The Lists workspace (spec §8.1).</summary>
public sealed partial class ListsPage : ListsPageBase
{
    public ListsPage()
    {
        InitializeComponent();
        ViewModel.ErdNodes.CollectionChanged += OnErdChanged;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ListsWorkspaceViewModel.Overview)) ShowOverview();
        };
        ShowOverview();
    }

    private IDialogService Dialogs => App.Services.GetRequiredService<IDialogService>();

    private void ShowOverview()
    {
        var mode = ViewModel.Overview;
        CardsView.Visibility = ListsXaml.Visible(mode == ListsOverview.Cards);
        GridPanel.Visibility = ListsXaml.Visible(mode == ListsOverview.Grid);
        ListTree.Visibility = ListsXaml.Visible(mode == ListsOverview.Tree);
        ErdPanel.Visibility = ListsXaml.Visible(mode == ListsOverview.Erd);
    }

    private async void OnFilterChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tag && Enum.TryParse<ListFilter>(tag, out var filter))
            await ViewModel.SetFilterAsync(filter);
    }

    private async void OnOverviewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tag && Enum.TryParse<ListsOverview>(tag, out var mode))
            await ViewModel.SetOverviewAsync(mode);
    }

    private async void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        await ViewModel.SearchAsync();

    // ── Lists ──

    private void OnListClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is List list) ViewModel.OpenList(list);
    }

    private void OnListTreeInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is ListTreeNode node) ViewModel.OpenList(node.List);
    }

    private static List? ListOf(object sender) => (sender as FrameworkElement)?.DataContext as List;

    private void OnOpenListClick(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) ViewModel.OpenList(list);
    }

    private async void OnShareListClick(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) await ViewModel.ShareListAsync(list);
    }

    private async void OnRestoreListClick(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) await ViewModel.RestoreListAsync(list);
    }

    private async void OnDeleteListClick(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is { } list) await ViewModel.DeleteListAsync(list);
    }

    private async void OnMoveListClick(object sender, RoutedEventArgs e)
    {
        if (ListOf(sender) is not { } list) return;
        var picker = new ComboBox { Header = "Folder", HorizontalAlignment = HorizontalAlignment.Stretch };
        picker.Items.Add(new Choice(null, "No folder"));
        foreach (var f in ViewModel.AllFolders) picker.Items.Add(new Choice(f.Id, f.Name));
        picker.SelectedIndex = 0;
        var dialog = new ContentDialog { Title = $"Move “{list.Title}”", Content = picker, PrimaryButtonText = "Move", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ListsXaml.ShowAsync(dialog) == ContentDialogResult.Primary && picker.SelectedItem is Choice choice)
            await ViewModel.MoveListToFolderAsync(list, choice.Id);
    }

    private async void OnNewListClick(object sender, RoutedEventArgs e)
    {
        var wizard = await ViewModel.NewListAsync();
        if (wizard is null) return;
        await ListsXaml.ShowAsync(new NewListDialog(wizard));
    }

    // ── Folders ──

    private async void OnFolderInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNode folder) await ViewModel.SelectFolderAsync(folder);
    }

    private static FolderNode? FolderOf(object sender) => (sender as FrameworkElement)?.DataContext as FolderNode;

    private async void OnNewFolderClick(object sender, RoutedEventArgs e)
    {
        var name = await Dialogs.PromptAsync("New folder", "Folder name (up to 80 characters)");
        if (name is not null) await ViewModel.CreateFolderAsync(name);
    }

    private async void OnNewSubfolderClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is not { } parent) return;
        var name = await Dialogs.PromptAsync("New folder", $"Folder inside “{parent.Name}”");
        if (name is not null) await ViewModel.CreateFolderAsync(name, parent.Id);
    }

    private async void OnRenameFolderClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is not { } folder) return;
        var name = await Dialogs.PromptAsync("Rename folder", "New name", folder.Name);
        if (name is not null) await ViewModel.RenameFolderAsync(folder, name);
    }

    private async void OnMoveFolderTopClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is { } folder) await ViewModel.MoveFolderAsync(folder, null);
    }

    private async void OnShareFolderClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is { } folder) await ViewModel.ShareFolderAsync(folder);
    }

    private async void OnWatchFolderClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is { } folder) await ViewModel.ToggleWatchFolderAsync(folder);
    }

    private async void OnDeleteFolderKeepClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is { } folder) await ViewModel.DeleteFolderAsync(folder, keepContents: true);
    }

    private async void OnDeleteFolderAllClick(object sender, RoutedEventArgs e)
    {
        if (FolderOf(sender) is { } folder) await ViewModel.DeleteFolderAsync(folder, keepContents: false);
    }

    // ── Entity diagram: boxes and lines on a Canvas; pan/zoom from the ScrollViewer; click to open ──

    private void OnErdChanged(object? sender, NotifyCollectionChangedEventArgs e) => DispatcherQueue.TryEnqueue(DrawErd);

    private void DrawErd()
    {
        ErdCanvas.Children.Clear();
        ErdCanvas.Width = ViewModel.ErdWidth;
        ErdCanvas.Height = ViewModel.ErdHeight;
        var stroke = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        foreach (var edge in ViewModel.ErdEdges)
        {
            var line = new Line
            {
                X1 = edge.X1, Y1 = edge.Y1, X2 = edge.X2, Y2 = edge.Y2,
                Stroke = stroke,
                StrokeThickness = edge.Kind == "parent" ? 2 : 1,
            };
            if (edge.Kind == "ref") line.StrokeDashArray = new DoubleCollection { 4, 2 };
            ErdCanvas.Children.Add(line);
            if (!string.IsNullOrEmpty(edge.Label))
            {
                var label = new TextBlock { Text = edge.Label, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
                Canvas.SetLeft(label, edge.LabelX);
                Canvas.SetTop(label, edge.LabelY - 16);
                ErdCanvas.Children.Add(label);
            }
        }
        foreach (var node in ViewModel.ErdNodes)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock { Text = node.Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            foreach (var fieldLine in node.FieldLines)
                panel.Children.Add(new TextBlock { Text = fieldLine, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            var box = new Button
            {
                Width = node.Width,
                Height = node.Height,
                Padding = new Thickness(8),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Top,
                Content = panel,
                Tag = node.Id,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, node.Title);
            box.Click += (_, _) => App.Services.GetRequiredService<INavigationService>().NavigateTo(Pages.ListDetail, node.Id);
            Canvas.SetLeft(box, node.X);
            Canvas.SetTop(box, node.Y);
            ErdCanvas.Children.Add(box);
        }
    }
}
