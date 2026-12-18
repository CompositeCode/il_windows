using InterlinedList.Core.Models;
using InterlinedList.Presentation.Lists;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Lists;

/// <summary>The Fields window (spec §8.3).</summary>
public sealed partial class FieldsEditorDialog : ContentDialog
{
    public FieldsEditorDialog(FieldsEditorViewModel editor)
    {
        Editor = editor;
        InitializeComponent();
        editor.ConfirmOverride = ConfirmInlineAsync;
        Closed += (_, _) => editor.ConfirmOverride = null;
    }

    /// <summary>Confirms with a flyout inside this dialog (a second ContentDialog can't open).</summary>
    private Task<bool> ConfirmInlineAsync(string title, string message, string confirm)
    {
        var done = new TaskCompletionSource<bool>();
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, MaxWidth = 320 };
        panel.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = confirm, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = "Cancel" };
        ok.Click += (_, _) => { done.TrySetResult(true); flyout.Hide(); };
        cancel.Click += (_, _) => { done.TrySetResult(false); flyout.Hide(); };
        flyout.Closed += (_, _) => done.TrySetResult(false);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.ShowAt(FieldList);
        return done.Task;
    }

    public FieldsEditorViewModel Editor { get; }

    private static FieldEditorViewModel? FieldOf(object sender) => (sender as FrameworkElement)?.DataContext as FieldEditorViewModel;

    private async void OnUpClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) await Editor.MoveUpAsync(f);
    }

    private async void OnDownClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) await Editor.MoveDownAsync(f);
    }

    private async void OnArchiveClick(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } f) await Editor.ArchiveAsync(f);
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Field f) await Editor.RestoreAsync(f);
    }

    /// <summary>Drag-to-reorder: <c>PUT …/fields:order</c> with the new order.</summary>
    private async void OnFieldsReordered(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        await Editor.ReorderAsync(Editor.Fields.Where(f => !f.IsNew).Select(f => f.Key).ToList());
}
