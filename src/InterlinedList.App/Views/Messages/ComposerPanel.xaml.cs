using System.Collections.Specialized;
using System.ComponentModel;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace InterlinedList.App.Views.Messages;

/// <summary>
/// The composer (spec §6.2): inline on Home, under a thread, and on the Compose page. Drag-and-drop
/// and paste attach files; Ctrl+Enter posts.
/// </summary>
public sealed partial class ComposerPanel : UserControl
{
    public static readonly DependencyProperty ComposerProperty = DependencyProperty.Register(
        nameof(Composer), typeof(ComposerViewModel), typeof(ComposerPanel), new PropertyMetadata(null, OnComposerChanged));

    public ComposerPanel()
    {
        InitializeComponent();
    }

    public ComposerViewModel? Composer
    {
        get => (ComposerViewModel?)GetValue(ComposerProperty);
        set => SetValue(ComposerProperty, value);
    }

    /// <summary>Puts the caret in the text box (Ctrl+N, Reply).</summary>
    public void FocusEditor() => Editor.Focus(FocusState.Programmatic);

    private static void OnComposerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var panel = (ComposerPanel)d;
        if (e.OldValue is ComposerViewModel old)
        {
            old.PropertyChanged -= panel.OnComposerPropertyChanged;
            old.TagSuggestions.CollectionChanged -= panel.OnSuggestionsChanged;
            old.PeopleSuggestions.CollectionChanged -= panel.OnSuggestionsChanged;
        }
        if (e.NewValue is ComposerViewModel composer)
        {
            composer.PropertyChanged += panel.OnComposerPropertyChanged;
            composer.TagSuggestions.CollectionChanged += panel.OnSuggestionsChanged;
            composer.PeopleSuggestions.CollectionChanged += panel.OnSuggestionsChanged;
        }
        panel.Bindings.Update();
        panel.SyncVisibility();
    }

    private void OnComposerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComposerViewModel.Visibility)) DispatcherQueue.TryEnqueue(SyncVisibility);
    }

    private void SyncVisibility()
    {
        if (Composer is not { } composer) return;
        VisibilityBox.SelectedItem = composer.VisibilityOptions.FirstOrDefault(o => o.Key == composer.Visibility);
    }

    private void OnVisibilitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Composer is { } composer && VisibilityBox.SelectedItem is VisibilityOption option && option.Key != composer.Visibility)
            composer.Visibility = option.Key;
    }

    private void OnSuggestionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            TagSuggestionList.Visibility = Composer?.TagSuggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PeopleSuggestionList.Visibility = Composer?.PeopleSuggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });

    private async void OnEditorSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (Composer is { } composer) await composer.UpdateSuggestionsAsync(Editor.SelectionStart);
    }

    private void OnTagSuggestionClick(object sender, ItemClickEventArgs e)
    {
        if (Composer is { } composer && e.ClickedItem is TagSuggestion tag) PlaceCaret(composer.AcceptSuggestion(tag.Display));
    }

    private void OnPersonSuggestionClick(object sender, ItemClickEventArgs e)
    {
        if (Composer is { } composer && e.ClickedItem is UserMini person && person.Handle is { } handle) PlaceCaret(composer.AcceptSuggestion(handle));
    }

    private void PlaceCaret(int caret)
    {
        Editor.Focus(FocusState.Programmatic);
        Editor.SelectionStart = Math.Min(caret, Editor.Text.Length);
        Editor.SelectionLength = 0;
    }

    private void OnRemoveMediaClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ComposerMediaItem item) Composer?.RemoveMediaCommand.Execute(item);
    }

    private void OnPostAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Composer?.PostCommand.CanExecute(null) == true) Composer.PostCommand.Execute(null);
        args.Handled = true;
    }

    // ── Drag-and-drop and paste ──

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Attach";
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (Composer is not { } composer || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var files = await ToPickedFilesAsync(await e.DataView.GetStorageItemsAsync());
            if (files.Count > 0) await composer.AddFilesAsync(files);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnEditorPaste(object sender, TextControlPasteEventArgs e)
    {
        if (Composer is not { } composer) return;
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true;
            var files = await ToPickedFilesAsync(await content.GetStorageItemsAsync());
            if (files.Count > 0) await composer.AddFilesAsync(files);
        }
        else if (content.Contains(StandardDataFormats.Bitmap))
        {
            e.Handled = true;
            var reference = await content.GetBitmapAsync();
            using var stream = await reference.OpenReadAsync();
            var bytes = new byte[stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }
            var type = string.IsNullOrEmpty(stream.ContentType) ? "image/png" : stream.ContentType;
            await composer.AddFilesAsync([new PickedFile("pasted-image.png", type, bytes.Length, () => new MemoryStream(bytes))]);
        }
    }

    private static async Task<IReadOnlyList<PickedFile>> ToPickedFilesAsync(IReadOnlyList<IStorageItem> items)
    {
        var files = new List<PickedFile>();
        foreach (var file in items.OfType<StorageFile>())
        {
            var props = await file.GetBasicPropertiesAsync();
            var path = file.Path;
            files.Add(new PickedFile(file.Name,
                string.IsNullOrEmpty(file.ContentType) ? MediaUploader.ContentTypeFor(file.Name) : file.ContentType,
                (long)props.Size, () => File.OpenRead(path)));
        }
        return files;
    }
}
