using System.ComponentModel;
using InterlinedList.App.Services;
using InterlinedList.Presentation.Messages;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

/// <summary>One message (spec §6.1) with its actions; used by every Messages page.</summary>
public sealed partial class MessageCard : UserControl
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(MessageItemViewModel), typeof(MessageCard), new PropertyMetadata(null, OnItemChanged));

    public MessageCard()
    {
        InitializeComponent();
    }

    public MessageItemViewModel? Item
    {
        get => (MessageItemViewModel?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    private static void OnItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (MessageCard)d;
        if (e.OldValue is MessageItemViewModel old) old.PropertyChanged -= card.OnItemPropertyChanged;
        if (e.NewValue is MessageItemViewModel item) item.PropertyChanged += card.OnItemPropertyChanged;
        card.Bindings.Update();
        card.RenderContent();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MessageItemViewModel.Content))
            DispatcherQueue.TryEnqueue(RenderContent);
    }

    private void RenderContent() => MarkdownRenderer.Render(ContentText, Item?.ContentBlocks);

    private void OnEditHistoryOpening(object sender, object e)
    {
        if (Item is { } item) item.LoadEditHistoryCommand.Execute(null);
    }

    private async void OnLinkCardClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string url) return;
        if (!await App.Services.GetRequiredService<LinkNavigator>().TryOpenAsync(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            await App.Services.GetRequiredService<ILauncher>().OpenAsync(uri);
    }

    private void OnRetrySyndicationClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is SyndicationStatusViewModel job && Item is { } item)
            item.RetrySyndicationCommand.Execute(job);
    }

    /// <summary>Edit: load the latest version (and its ETag), then the Edit dialog.</summary>
    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item) return;
        var editor = await item.BeginEditAsync();
        if (editor is null) return;
        var dialog = new EditMessageDialog(editor);
        await ShowAsync(dialog);
    }

    /// <summary>Report: reason and details, then <c>POST /v1/messages/{id}/report</c>.</summary>
    private async void OnReportClick(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item) return;
        var dialog = new ReportDialog(item.HasReported);
        if (await ShowAsync(dialog) == ContentDialogResult.Primary && dialog.Request is { } request)
            await item.ReportCommand.ExecuteAsync(request);
    }

    private static Task<ContentDialogResult> ShowAsync(ContentDialog dialog) =>
        App.Services.GetRequiredService<IDialogService>() is DialogService dialogs
            ? dialogs.ShowAsync(dialog)
            : Task.FromResult(ContentDialogResult.None);
}
