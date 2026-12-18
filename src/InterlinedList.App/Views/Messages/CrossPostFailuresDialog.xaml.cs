using InterlinedList.Core.Models;
using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InterlinedList.App.Views.Messages;

/// <summary>Recent cross-post failures and failed remote deletes, each with Retry (spec §6.4, §6.7).</summary>
public sealed partial class CrossPostFailuresDialog : ContentDialog
{
    public CrossPostFailuresDialog(CrossPostFailuresViewModel failures)
    {
        Failures = failures;
        InitializeComponent();
    }

    public CrossPostFailuresViewModel Failures { get; }

    private void OnRetryFailureClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is SyndicationFailuresDataItem item) Failures.RetryFailureCommand.Execute(item);
    }

    private void OnDismissFailureClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is SyndicationFailuresDataItem item) Failures.DismissFailureCommand.Execute(item);
    }

    private void OnRetryDeleteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FailedDeleteView item) Failures.RetryDeleteCommand.Execute(item);
    }
}
