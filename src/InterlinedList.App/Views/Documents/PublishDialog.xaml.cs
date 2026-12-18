using InterlinedList.Presentation.Documents;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace InterlinedList.App.Views.Documents;

/// <summary>Publish / Blog post (spec §7.11): publish, schedule, update or unpublish.</summary>
public sealed partial class PublishDialog : ContentDialog
{
    private bool _completed;

    public PublishDialog(PublishDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SecondaryButtonText = viewModel.IsPublished ? "Unpublish" : "";
        IsPrimaryButtonEnabled = viewModel.Document is not null;
        ShowHero(viewModel.HeroUrl);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PublishDialogViewModel.HeroUrl)) ShowHero(ViewModel.HeroUrl);
        };
        viewModel.Completed += (_, _) => _completed = true;
    }

    public PublishDialogViewModel ViewModel { get; }

    private void ShowHero(string? url) =>
        HeroImage.Source = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;

    private async void OnPublishClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            _completed = false;
            await ViewModel.PublishCommand.ExecuteAsync(null);
            args.Cancel = !_completed; // keep the dialog open to show what to fix
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnUnpublishClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // The confirmation is a dialog of its own and only one ContentDialog can be open at a
        // time, so this one closes first (DialogService queues the confirmation after it).
        Closed += async (_, _) => await ViewModel.UnpublishCommand.ExecuteAsync(null);
    }
}
