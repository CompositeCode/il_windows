using System.ComponentModel;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Lists;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace InterlinedList.App.Views.Lists;

public abstract class ListDetailPageBase : ViewModelPage<ListDetailViewModel> { }

/// <summary>A list (spec §8.4–8.9): table, Kanban, calendar, gallery and tree views, row details, and list actions.</summary>
public sealed partial class ListDetailPage : ListDetailPageBase
{
    private RowViewModel? _dragged;

    public ListDetailPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Fields.CollectionChanged += (_, _) => FillSortChoices();
    }

    private IDialogService Dialogs => App.Services.GetRequiredService<IDialogService>();

    // ── x:Bind helpers ──

    public static Brush ErrorBrush(bool hasError) => hasError
        ? new SolidColorBrush(Colors.IndianRed)
        : (Brush)Application.Current.Resources["TextControlBorderBrush"];

    public static double DayOpacity(bool isCurrentMonth) => isCurrentMonth ? 1 : 0.55;

    public static Windows.UI.Text.FontWeight TodayWeight(bool isToday) => isToday ? FontWeights.Bold : FontWeights.Normal;

    // ── View model → dialogs ──

    private async void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ListDetailViewModel.PendingConflict) when ViewModel.PendingConflict is { } conflict:
                var dialog = new ConflictDialog(conflict);
                var result = await ListsXaml.ShowAsync(dialog);
                if (result is ContentDialogResult.Primary or ContentDialogResult.Secondary) await ViewModel.ResolveConflictAsync();
                else if (ViewModel.PendingConflict == conflict) ViewModel.DiscardConflict();
                break;
            case nameof(ListDetailViewModel.Import) when ViewModel.Import is { } import:
                await ListsXaml.ShowAsync(new ImportCsvDialog(import));
                break;
            case nameof(ListDetailViewModel.CurrentView):
                SortDirection.IsChecked = ViewModel.SortDescending;
                SelectSortChoice();
                break;
        }
    }

    // ── Sorting (one key) ──

    private void FillSortChoices()
    {
        SortBox.Items.Clear();
        SortBox.Items.Add(new Choice("position", "Manual order"));
        foreach (var f in ViewModel.Fields) SortBox.Items.Add(new Choice(f.Key, f.Label));
        SortBox.Items.Add(new Choice("created_at", "Date created"));
        SortBox.Items.Add(new Choice("updated_at", "Date updated"));
        SelectSortChoice();
    }

    private bool _settingSort;

    private void SelectSortChoice()
    {
        _settingSort = true;
        SortBox.SelectedItem = SortBox.Items.OfType<Choice>().FirstOrDefault(c => c.Id == (ViewModel.SortField ?? "position"));
        _settingSort = false;
    }

    private async void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingSort || SortBox.SelectedItem is not Choice c) return;
        await ViewModel.SortByAsync(c.Id, SortDirection.IsChecked == true);
    }

    private async void OnSortDirectionClick(object sender, RoutedEventArgs e) =>
        await ViewModel.SortByAsync(ViewModel.SortField ?? "position", SortDirection.IsChecked == true);

    private static ColumnViewModel? ColumnOf(object sender) => (sender as FrameworkElement)?.DataContext as ColumnViewModel;

    private async void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) await ViewModel.ToggleSortAsync(c);
    }

    private async void OnSortAscClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) await ViewModel.SortByAsync(c.Key);
    }

    private async void OnSortDescClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) await ViewModel.SortByAsync(c.Key, descending: true);
    }

    private void OnWiderClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) ViewModel.ResizeColumn(c.Key, c.Width + 40);
    }

    private void OnNarrowerClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) ViewModel.ResizeColumn(c.Key, c.Width - 40);
    }

    private void OnHideColumnClick(object sender, RoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) ViewModel.HideColumn(c.Key);
    }

    private void OnColumnResize(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (ColumnOf(sender) is { } c) ViewModel.ResizeColumn(c.Key, c.Width + e.Delta.Translation.X);
    }

    // ── Search and filter ──

    private async void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => await ViewModel.SearchAsync();

    private async void OnApplyFilterClick(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.ApplyFilterAsync()) FilterFlyout.Hide();
    }

    private async void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.ClearFilterAsync();
        FilterFlyout.Hide();
    }

    // ── Cells: click to edit, Enter commits, Esc cancels, Alt+↑/↓ moves the row ──

    private static CellViewModel? CellOf(object sender) => (sender as FrameworkElement)?.DataContext as CellViewModel;

    private RowViewModel? RowOf(CellViewModel cell) => ViewModel.Rows.FirstOrDefault(r => r.Cells.Contains(cell));

    private void OnCellGotFocus(object sender, RoutedEventArgs e)
    {
        if (CellOf(sender) is not { } cell) return;
        cell.IsEditing = true;
        if (RowOf(cell) is { } row) ViewModel.FocusCell(row, cell.Key);
    }

    private async void OnCellLostFocus(object sender, RoutedEventArgs e)
    {
        if (CellOf(sender) is { IsEditing: true } cell && cell.IsDirty) await ViewModel.CommitCellAsync(cell);
        else if (CellOf(sender) is { } c) c.IsEditing = false;
    }

    private async void OnCellKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (CellOf(sender) is not { } cell) return;
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Enter when cell.Type is not (FieldTypes.Textarea or FieldTypes.Markdown):
                e.Handled = true;
                await ViewModel.CommitCellAsync(cell);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                ViewModel.CancelCellCommand.Execute(cell);
                break;
            case VirtualKey.Up when alt:
            case VirtualKey.Down when alt:
                e.Handled = true;
                if (RowOf(cell) is { } row)
                {
                    if (e.Key == VirtualKey.Up) await ViewModel.MoveRowUpAsync(row);
                    else await ViewModel.MoveRowDownAsync(row);
                }
                break;
        }
    }

    private async void OnRowsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!alt || e.Key is not (VirtualKey.Up or VirtualKey.Down)) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is RowViewModel row)
        {
            e.Handled = true;
            if (e.Key == VirtualKey.Up) await ViewModel.MoveRowUpAsync(row);
            else await ViewModel.MoveRowDownAsync(row);
        }
    }

    private async void OnUploadCellClick(object sender, RoutedEventArgs e)
    {
        if (CellOf(sender) is { } cell) await ViewModel.UploadCellAsync(cell);
    }

    private async void OnCellValuePicked(object sender, RoutedEventArgs e)
    {
        if (CellOf(sender) is { } cell) await ViewModel.CommitCellAsync(cell);
    }

    private async void OnCellDateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (CellOf(sender) is { } cell && cell.IsDirty) await ViewModel.CommitCellAsync(cell);
    }

    private async void OnCellSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CellOf(sender) is { } cell && cell.IsDirty) await ViewModel.CommitCellAsync(cell);
    }

    private async void OnCellRatingChanged(RatingControl sender, object args)
    {
        if (CellOf(sender) is { } cell && cell.IsDirty) await ViewModel.CommitCellAsync(cell);
    }

    /// <summary>Multi-cell clipboard data (tabs or several lines) pastes into the grid instead of the TextBox.</summary>
    private async void OnCellPaste(object sender, TextControlPasteEventArgs e)
    {
        if (CellOf(sender) is not { } cell || RowOf(cell) is not { } row) return;
        var text = await ClipboardTextAsync();
        if (text is null || (!text.Contains('\t') && !text.TrimEnd('\r', '\n').Contains('\n'))) return;
        e.Handled = true;
        await ViewModel.PasteAsync(text, row, cell.Key);
    }

    private static async Task<string?> ClipboardTextAsync()
    {
        var content = Clipboard.GetContent();
        return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
    }

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        if (await ClipboardTextAsync() is { } text) await ViewModel.PasteAsync(text);
    }

    private async void OnPasteAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (await ClipboardTextAsync() is { } text) await ViewModel.PasteAsync(text);
    }

    private async void OnRefreshAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ViewModel.RefreshAsync();
    }

    private async void OnUndoPasteClick(object sender, RoutedEventArgs e) => await ViewModel.UndoPasteAsync();

    // ── Rows ──

    private async void OnOpenRowClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RowViewModel row) await ViewModel.OpenRowDetailsAsync(row);
    }

    private async void OnDeleteSelectedClick(object sender, RoutedEventArgs e) => await ViewModel.DeleteSelectedAsync();

    private async void OnRestoreDeletedClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in ViewModel.RecentlyDeleted.ToList())
            if (!await ViewModel.RestoreRowAsync(row)) break;
    }

    private async void OnImportClick(object sender, RoutedEventArgs e) => await ViewModel.StartImportAsync();

    /// <summary>The Add row form, with "Add another".</summary>
    private async void OnAddRowClick(object sender, RoutedEventArgs e)
    {
        var form = ViewModel.OpenAddRow();
        var items = new ItemsControl { ItemsSource = form.Items, ItemTemplate = (DataTemplate)Resources["FormField"] };
        var another = new CheckBox { Content = "Add another", IsChecked = ViewModel.AddAnother };
        another.Checked += (_, _) => ViewModel.AddAnother = true;
        another.Unchecked += (_, _) => ViewModel.AddAnother = false;
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var panel = new StackPanel { Spacing = 8, MinWidth = 420 };
        panel.Children.Add(error);
        panel.Children.Add(items);
        panel.Children.Add(another);
        var dialog = new ContentDialog
        {
            Title = "Add row",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Add",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var created = await ViewModel.SubmitNewRowAsync();
                error.Message = form.Error ?? ViewModel.ErrorMessage ?? "";
                error.IsOpen = created is null;
                // Keep the form open to add another (it has been reset).
                args.Cancel = created is null || ViewModel.AddAnother;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await ListsXaml.ShowAsync(dialog);
        ViewModel.CloseAddRow();
    }

    // ── Row details pane ──

    private async void OnEditCommentClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowComment comment || ViewModel.RowDetails is not { } details) return;
        var text = await Dialogs.PromptAsync("Edit comment", "Comment", comment.Body);
        if (text is not null) await details.EditCommentAsync(comment, text);
    }

    private async void OnDeleteCommentClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RowComment comment || ViewModel.RowDetails is not { } details) return;
        if (await Dialogs.ConfirmAsync("Delete comment?", "This can't be undone.", "Delete", destructive: true))
            await details.DeleteCommentAsync(comment);
    }

    private async void OnRestoreVersionClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RowHistoryItem item && ViewModel.RowDetails is { } details)
            await details.RestoreVersionAsync(item);
    }

    // ── Header actions ──

    private void OnBreadcrumbClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ListBreadcrumbsItem crumb) ViewModel.OpenBreadcrumbCommand.Execute(crumb);
    }

    private async void OnWatchClick(object sender, RoutedEventArgs e) => await ViewModel.ToggleWatchAsync();

    private async void OnFieldsClick(object sender, RoutedEventArgs e)
    {
        var editor = await ViewModel.OpenFieldsEditorAsync();
        await ListsXaml.ShowAsync(new FieldsEditorDialog(editor));
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.OpenSettingsAsync() is not { } settings) return;
        var dialog = new ListSettingsDialog(settings);
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try { args.Cancel = !await ViewModel.SaveSettingsAsync(); }
            finally { deferral.Complete(); }
        };
        await ListsXaml.ShowAsync(dialog);
    }

    private async void OnDuplicateClick(object sender, RoutedEventArgs e)
    {
        var title = new TextBox { Header = "Title", Text = ViewModel.Title + " (copy)" };
        var rows = new CheckBox { Content = "Include rows", IsChecked = true };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(title);
        panel.Children.Add(rows);
        var dialog = new ContentDialog { Title = "Duplicate list", Content = panel, PrimaryButtonText = "Duplicate", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ListsXaml.ShowAsync(dialog) == ContentDialogResult.Primary)
            await ViewModel.DuplicateAsync(title.Text, rows.IsChecked == true);
    }

    private async void OnSaveTemplateClick(object sender, RoutedEventArgs e)
    {
        var name = new TextBox { Header = "Template name", Text = ViewModel.Title };
        var rows = new CheckBox { Content = "Include up to 10 sample rows", IsChecked = true };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(name);
        panel.Children.Add(rows);
        var dialog = new ContentDialog { Title = "Save as template", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ListsXaml.ShowAsync(dialog) == ContentDialogResult.Primary)
            await ViewModel.SaveAsTemplateAsync(name.Text, rows.IsChecked == true);
    }

    private async void OnTransferClick(object sender, RoutedEventArgs e)
    {
        var handle = await Dialogs.PromptAsync("Transfer ownership", "The new owner's handle. You'll stay on as a manager.", "@handle");
        if (handle is not null) await ViewModel.TransferAsync(handle);
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadRelationsAsync();
        var target = new ComboBox { Header = "Connect to", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var n in ViewModel.OtherLists) target.Items.Add(new Choice(n.Id, n.Title));
        var label = new TextBox { Header = "Label (optional)", PlaceholderText = "e.g. assigned to" };
        var existing = new StackPanel { Spacing = 4 };
        foreach (var c in ViewModel.Connections)
        {
            var other = c.FromListId == ViewModel.ListId ? c.ToListId : c.FromListId;
            var row = new Grid();
            row.Children.Add(new TextBlock { Text = $"{ViewModel.OtherLists.FirstOrDefault(n => n.Id == other)?.Title ?? other} {c.Label}", VerticalAlignment = VerticalAlignment.Center });
            var remove = new Button { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Right };
            remove.Click += async (_, _) => { await ViewModel.DisconnectAsync(c); row.Visibility = Visibility.Collapsed; };
            row.Children.Add(remove);
            existing.Children.Add(row);
        }
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(existing);
        panel.Children.Add(target);
        panel.Children.Add(label);
        var dialog = new ContentDialog { Title = "Connect lists", Content = panel, PrimaryButtonText = "Connect", CloseButtonText = "Close", DefaultButton = ContentDialogButton.Primary };
        if (await ListsXaml.ShowAsync(dialog) == ContentDialogResult.Primary && target.SelectedItem is Choice { Id: { } id })
            await ViewModel.ConnectAsync(id, label.Text);
    }

    private async void OnAddChildClick(object sender, RoutedEventArgs e)
    {
        var title = await Dialogs.PromptAsync("Add child list", "Title of the new list (it appears under this one)");
        if (title is not null) await ViewModel.AddChildListAsync(title, open: true);
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string format) await ViewModel.ExportAsync(format);
    }

    // ── Views (switcher, create, fork, defaults) ──

    private void OnViewMenuOpening(object sender, object e)
    {
        ViewMenu.Items.Clear();
        void AddSection(string title, IEnumerable<View> views)
        {
            var list = views.ToList();
            if (list.Count == 0) return;
            ViewMenu.Items.Add(new MenuFlyoutItem { Text = title, IsEnabled = false });
            foreach (var v in list)
            {
                var item = new RadioMenuFlyoutItem { Text = v.Name + (v.IsDefault ? " (default)" : ""), GroupName = "views", IsChecked = v.Id == ViewModel.CurrentView?.Id };
                item.Click += async (_, _) => await ViewModel.SelectViewAsync(v);
                ViewMenu.Items.Add(item);
            }
        }
        AddSection("Shared views", ViewModel.SharedViews);
        AddSection("My views", ViewModel.PersonalViews);
        ViewMenu.Items.Add(new MenuFlyoutSeparator());
        var create = new MenuFlyoutItem { Text = "New view…" };
        create.Click += async (_, _) => await CreateViewAsync();
        ViewMenu.Items.Add(create);
        if (ViewModel.CurrentView is not { } current) return;
        var save = new MenuFlyoutItem { Text = "Save changes to this view", IsEnabled = ViewModel.CanEditCurrentView };
        save.Click += async (_, _) => await ViewModel.SaveViewAsync();
        var fork = new MenuFlyoutItem { Text = "Fork to a personal view" };
        fork.Click += async (_, _) => await ViewModel.ForkViewAsync(current);
        var mine = new MenuFlyoutItem { Text = "Make my default" };
        mine.Click += async (_, _) => await ViewModel.MakeMyDefaultAsync(current);
        var everyone = new MenuFlyoutItem { Text = "Make default for everyone", IsEnabled = current.Scope == "shared" && ViewModel.CanManage };
        everyone.Click += async (_, _) => await ViewModel.MakeDefaultForEveryoneAsync(current);
        var delete = new MenuFlyoutItem { Text = "Delete view", IsEnabled = ViewModel.CanEditCurrentView };
        delete.Click += async (_, _) => await ViewModel.DeleteViewAsync(current);
        foreach (var i in new MenuFlyoutItemBase[] { save, fork, mine, everyone, new MenuFlyoutSeparator(), delete }) ViewMenu.Items.Add(i);
    }

    private async Task CreateViewAsync()
    {
        var name = new TextBox { Header = "Name" };
        var kind = new ComboBox { Header = "Layout", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var k in new[] { ("table", "Table"), ("kanban", "Kanban"), ("calendar", "Calendar"), ("gallery", "Gallery"), ("tree", "Tree") })
            kind.Items.Add(new Choice(k.Item1, k.Item2));
        kind.SelectedIndex = 0;
        var shared = new CheckBox { Content = "Shared with everyone (managers only)", IsEnabled = ViewModel.CanManage };
        var panel = new StackPanel { Spacing = 8, MinWidth = 320 };
        panel.Children.Add(name);
        panel.Children.Add(kind);
        panel.Children.Add(shared);
        panel.Children.Add(new TextBlock { Text = "The view keeps the current filter, sort and columns.", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        var dialog = new ContentDialog { Title = "New view", Content = panel, PrimaryButtonText = "Create", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ListsXaml.ShowAsync(dialog) == ContentDialogResult.Primary)
            await ViewModel.CreateViewAsync(name.Text, (kind.SelectedItem as Choice)?.Id ?? "table", shared.IsChecked == true);
    }

    // ── Kanban and calendar: drag cards ──

    private void OnCardDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragged = e.Items.FirstOrDefault() as RowViewModel;
        if (_dragged is null) { e.Cancel = true; return; }
        e.Data.SetText(_dragged.Id);
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        if (_dragged is not null) e.AcceptedOperation = DataPackageOperation.Move;
    }

    private async void OnKanbanDrop(object sender, DragEventArgs e)
    {
        if (_dragged is { } card && (sender as FrameworkElement)?.DataContext is KanbanColumnViewModel column && ViewModel.Kanban is { } kanban)
            await kanban.MoveCardAsync(card, column);
        _dragged = null;
    }

    private async void OnCalendarDrop(object sender, DragEventArgs e)
    {
        if (_dragged is { } card && (sender as FrameworkElement)?.DataContext is CalendarDayViewModel day && ViewModel.Calendar is { } calendar)
            await calendar.RescheduleAsync(card, day.Date);
        _dragged = null;
    }

    private async void OnKanbanMoreClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is KanbanColumnViewModel column && ViewModel.Kanban is { } kanban)
            await kanban.LoadMoreAsync(column);
    }

    private async void OnCardClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RowViewModel row) await ViewModel.OpenRowDetailsAsync(row);
    }

    private async void OnGalleryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GalleryCardViewModel card) await ViewModel.OpenRowDetailsAsync(card.Row);
    }

    // ── Tree: drag to re-parent ──

    private async void OnTreeDragCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
    {
        if (args.DropResult != DataPackageOperation.Move || args.Items.FirstOrDefault() is not TreeNodeViewModel node || ViewModel.Tree is not { } tree) return;
        await tree.ReparentAsync(node, args.NewParentItem as TreeNodeViewModel);
    }

    private async void OnTreeInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is TreeNodeViewModel node) await ViewModel.OpenRowDetailsAsync(node.Row);
    }
}
