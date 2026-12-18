using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml;

namespace InterlinedList.App.Views.Messages;

public abstract class ThreadPageBase : ViewModelPage<ThreadViewModel> { }

/// <summary>A thread (spec §6.3): ancestors, the message, nested replies and the reply composer.</summary>
public sealed partial class ThreadPage : ThreadPageBase
{
    public ThreadPage()
    {
        InitializeComponent();
    }

    private void OnContinueThreadClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ThreadEntryViewModel entry) ViewModel.ContinueThreadCommand.Execute(entry);
    }
}
