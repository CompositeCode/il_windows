using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

/// <summary>Edit dialog (spec §6.4). Stays open on a validation error or a version conflict.</summary>
public sealed partial class EditMessageDialog : ContentDialog
{
    public EditMessageDialog(EditMessageViewModel editor)
    {
        Editor = editor;
        InitializeComponent();
        BuildVisibility();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditMessageViewModel.VisibilityOptions) or nameof(EditMessageViewModel.Visibility))
                DispatcherQueue.TryEnqueue(BuildVisibility);
        };
    }

    public EditMessageViewModel Editor { get; }

    /// <summary>Radio buttons; wider options than the original are disabled.</summary>
    private void BuildVisibility()
    {
        VisibilityPanel.Children.Clear();
        foreach (var option in Editor.VisibilityOptions)
        {
            var radio = new RadioButton
            {
                Content = option.Label,
                GroupName = "EditVisibility",
                IsEnabled = option.IsEnabled,
                IsChecked = option.Key == Editor.Visibility,
                Tag = option.Key,
            };
            radio.Checked += (s, _) => Editor.Visibility = (string)((RadioButton)s).Tag;
            VisibilityPanel.Children.Add(radio);
        }
    }

    private async void OnSaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            await Editor.SaveCommand.ExecuteAsync(null);
            args.Cancel = !Editor.Saved;
        }
        finally
        {
            deferral.Complete();
        }
    }
}
