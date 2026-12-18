using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

/// <summary>ReportDialog (spec §6.8, §11): Spam, Harassment, Misinformation, Inappropriate, Illegal, Other.</summary>
public sealed partial class ReportDialog : ContentDialog
{
    public ReportDialog(bool alreadyReported)
    {
        InitializeComponent();
        foreach (var reason in MessageItemViewModel.ReportReasons) Reasons.Items.Add(reason.Label);
        UpdateNote.Visibility = alreadyReported ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What to send, once the person chose a reason.</summary>
    public ReportRequest? Request =>
        Reasons.SelectedIndex is >= 0 and var i && i < MessageItemViewModel.ReportReasons.Count
            ? new ReportRequest(MessageItemViewModel.ReportReasons[i].Key, string.IsNullOrWhiteSpace(Details.Text) ? null : Details.Text.Trim())
            : null;

    private void OnReasonChanged(object sender, SelectionChangedEventArgs e) => IsPrimaryButtonEnabled = Reasons.SelectedIndex >= 0;
}
