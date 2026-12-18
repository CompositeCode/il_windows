using InterlinedList.Presentation.Messages;
using Microsoft.UI.Xaml.Navigation;

namespace InterlinedList.App.Views.Messages;

public abstract class ComposePageBase : ViewModelPage<ComposerViewModel> { }

/// <summary>The standalone composer (Ctrl+N), also used for replies, quotes and continuing drafts.</summary>
public sealed partial class ComposePage : ComposePageBase
{
    public ComposePage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(Panel.FocusEditor);
    }
}
