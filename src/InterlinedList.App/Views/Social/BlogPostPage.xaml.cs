using InterlinedList.Presentation.Social;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace InterlinedList.App.Views.Social;

public abstract class BlogPostPageBase : ViewModelPage<BlogPostViewModel> { }

/// <summary>
/// The blog post reader (spec §12): the view model's sanitised HTML in WebView2, following the app
/// theme. Clicked links never navigate the reader: InterlinedList links open in-app, others in the browser.
/// </summary>
public sealed partial class BlogPostPage : BlogPostPageBase
{
    private bool _ready;

    public BlogPostPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BlogPostViewModel.Html)) _ = ShowAsync();
        };
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += async (_, _) => await ShowAsync();
    }

    private async Task EnsureReaderAsync()
    {
        if (_ready) return;
        await Reader.EnsureCoreWebView2Async();
        var core = Reader.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsScriptEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        _ready = true;
        ApplyTheme();
    }

    private async Task ShowAsync()
    {
        if (!IsLoaded || ViewModel.Html.Length == 0) return;
        try
        {
            await EnsureReaderAsync();
            Reader.NavigateToString(ViewModel.Html);
        }
        catch (Exception)
        {
            // WebView2 runtime missing or failed: the error is visible as a blank reader; Open in browser still works.
            ViewModel.ErrorMessage = "This post can't be shown here. Use Open in browser.";
        }
    }

    private void ApplyTheme()
    {
        if (!_ready) return;
        Reader.CoreWebView2.Profile.PreferredColorScheme = ActualTheme == ElementTheme.Dark
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;
    }

    /// <summary>Only the page itself loads in the reader; link clicks are routed.</summary>
    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "data" or "about") return; // NavigateToString
        args.Cancel = true;
        if (args.IsUserInitiated || uri.Scheme is "http" or "https" or "mailto")
            DispatcherQueue.TryEnqueue(async () => await ViewModel.OpenLinkAsync(uri));
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
            DispatcherQueue.TryEnqueue(async () => await ViewModel.OpenLinkAsync(uri));
    }

    private void OnTagClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag) ViewModel.OpenTagCommand.Execute(tag);
    }
}
