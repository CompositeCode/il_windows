using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace InterlinedList.App.Views;

/// <summary>Shown for a page key with no registered page.</summary>
public sealed partial class PlaceholderPage : Page
{
    public PlaceholderPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e) =>
        Message.Text = $"'{e.Parameter}' isn't available yet.";
}
