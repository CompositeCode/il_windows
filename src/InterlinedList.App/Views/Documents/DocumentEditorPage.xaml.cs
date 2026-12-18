using System.Diagnostics;
using System.Text.Json;
using InterlinedList.Api;
using InterlinedList.Api.Clients;
using InterlinedList.Presentation.Documents;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;

namespace InterlinedList.App.Views.Documents;

public abstract class DocumentEditorPageBase : ViewModelPage<DocumentEditorViewModel> { }

/// <summary>
/// One document (spec §7.3–§7.5): the WebView2 editor in live mode (sandboxed to the
/// <c>app.interlinedlist.local</c> virtual host mapped to the bundled <c>Editor</c> folder), a
/// Markdown text box in Markdown mode, or a read-only rendering; with the toolbar mirror and the
/// Comments and Versions panes.
/// </summary>
public sealed partial class DocumentEditorPage : DocumentEditorPageBase
{
    private WebView2EditorBridge? _bridge;
    private bool _left;

    public DocumentEditorPage()
    {
        LoadBundleSchemaVersion();
        InitializeComponent();
        ViewModel.Theme = ActualTheme == ElementTheme.Dark ? "dark" : "light";
        ActualThemeChanged += (_, _) => ViewModel.Theme = ActualTheme == ElementTheme.Dark ? "dark" : "light";
        ViewModel.PublishRequested += async (_, vm) =>
            await ((InterlinedList.App.Services.DialogService)App.Services.GetRequiredService<IDialogService>()).ShowAsync(new PublishDialog(vm));
        ViewModel.Comments.HighlightRequested += async (_, quote) => await HighlightAsync(quote);
        ViewModel.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(DocumentEditorViewModel.ReadOnlyHtml)) await ShowReadOnlyAsync();
            else if (e.PropertyName == nameof(DocumentEditorViewModel.ShowComments) && ViewModel.ShowComments) await MarkQuotesAsync();
        };
        Loaded += async (_, _) => await InitializeEditorAsync();
        Unloaded += (_, _) => CloseWebViews();
    }

    /// <summary>Leaves the document (its window closed).</summary>
    internal void Leave()
    {
        if (_left) return;
        _left = true;
        ViewModel.OnNavigatedFrom();
        CloseWebViews();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        _left = true;
        base.OnNavigatedFrom(e);
    }

    /// <summary>The schema version the bundled editor targets (written by its build as schema-version.txt).</summary>
    private static void LoadBundleSchemaVersion()
    {
        var info = App.Services.GetRequiredService<EditorBundleInfo>();
        if (info.SchemaVersion is not null) return;
        var file = Path.Combine(AppContext.BaseDirectory, "Editor", "schema-version.txt");
        if (File.Exists(file)) info.SchemaVersion = File.ReadAllText(file).Trim();
    }

    // ── WebView2 ──

    private async Task InitializeEditorAsync()
    {
        try
        {
            await EditorView.EnsureCoreWebView2Async();
            var core = EditorView.CoreWebView2;
            var folder = Path.Combine(AppContext.BaseDirectory, "Editor");
            core.SetVirtualHostNameToFolderMapping(WebView2EditorBridge.Host, folder, CoreWebView2HostResourceAccessKind.DenyCors);
            Sandbox(core);
            await SetMediaCookiesAsync(core);

            _bridge = new WebView2EditorBridge(EditorView);
            await ViewModel.AttachBridgeAsync(_bridge);
            EditorView.Source = new Uri(WebView2EditorBridge.Origin + "index.html");

            await ReadOnlyView.EnsureCoreWebView2Async();
            Sandbox(ReadOnlyView.CoreWebView2);
            await ShowReadOnlyAsync();
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = "The editor couldn't start: " + ex.Message;
        }
    }

    /// <summary>No navigation outside the editor's host: links open in the browser; no new windows.</summary>
    private void Sandbox(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.NavigationStarting += (_, args) =>
        {
            if (args.Uri.StartsWith(WebView2EditorBridge.Origin, StringComparison.OrdinalIgnoreCase) ||
                args.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                args.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                return;
            args.Cancel = true;
            OpenExternally(args.Uri);
        };
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            OpenExternally(args.Uri);
        };
    }

    private static void OpenExternally(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto")
            _ = App.Services.GetRequiredService<ILauncher>().OpenAsync(u);
    }

    /// <summary>Private media are signed with CloudFront cookies (spec §5.5); the editor's images need them.</summary>
    private static async Task SetMediaCookiesAsync(CoreWebView2 core)
    {
        try
        {
            var cookies = await App.Services.GetRequiredService<MediaClient>().GetCookiesAsync();
            var host = App.Services.GetRequiredService<ApiOptions>().BaseUrl.Host;
            foreach (var (name, value) in cookies.Cookies)
            {
                var cookie = core.CookieManager.CreateCookie(name, value, "." + host, string.IsNullOrEmpty(cookies.Path) ? "/" : cookies.Path);
                cookie.IsSecure = true;
                cookie.IsHttpOnly = true;
                if (DateTimeOffset.TryParse(cookies.ExpiresAt, out var expires))
                    cookie.Expires = expires.ToUnixTimeSeconds();
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
        }
        catch (Exception)
        {
            // Public images still show; private ones show once the cookies are available.
        }
    }

    private async Task ShowReadOnlyAsync()
    {
        if (ReadOnlyView.CoreWebView2 is null || ViewModel.ReadOnlyHtml is not { } body) return;
        var dark = ViewModel.Theme == "dark";
        var html = $$"""
            <!doctype html><html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src https: data:; style-src 'unsafe-inline'">
            <style>
              body { font-family: 'Segoe UI Variable Text','Segoe UI',sans-serif; max-width: 760px; margin: 24px auto; padding: 0 24px;
                     line-height: 1.6; background: {{(dark ? "#1f1f23" : "#ffffff")}}; color: {{(dark ? "#e8e8ec" : "#1b1b1f")}}; }
              a { color: {{(dark ? "#7aa7ff" : "#2563eb")}}; } img { max-width: 100%; }
              pre, code { font-family: 'Cascadia Code', Consolas, monospace; } table { border-collapse: collapse; }
              th, td { border: 1px solid #8884; padding: 4px 8px; }
            </style></head><body>{{body}}</body></html>
            """;
        ReadOnlyView.NavigateToString(html);
        await Task.CompletedTask;
    }

    private void CloseWebViews()
    {
        _bridge?.Detach();
        _bridge = null;
        EditorView.Close();
        ReadOnlyView.Close();
    }

    private async Task HighlightAsync(string quote)
    {
        // The anchor is a snapshot: find it in the document if it's still there ("not found" is normal).
        var view = ViewModel.IsLive ? EditorView : ViewModel.IsReadOnlyMode ? ReadOnlyView : null;
        if (view?.CoreWebView2 is { } core)
        {
            await core.ExecuteScriptAsync($"window.getSelection().removeAllRanges(); window.find({JsonSerializer.Serialize(quote)});");
        }
        else if (ViewModel.IsMarkdownMode)
        {
            var at = MarkdownBox.Text.IndexOf(quote, StringComparison.Ordinal);
            if (at >= 0)
            {
                MarkdownBox.Focus(FocusState.Programmatic);
                MarkdownBox.Select(at, quote.Length);
            }
        }
    }

    private async Task MarkQuotesAsync()
    {
        try
        {
            ViewModel.Comments.MarkQuotes(await ViewModel.GetCurrentMarkdownAsync());
        }
        catch (Exception)
        {
        }
    }

    // ── Header and toolbar ──

    private void OnTitleLostFocus(object sender, RoutedEventArgs e) => ViewModel.RenameCommand.Execute(null);

    private void OnTitleKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        ViewModel.RenameCommand.Execute(null);
    }

    private async void OnMarkdownImageClick(object sender, RoutedEventArgs e) => await ViewModel.InsertImageAsync(null);

    private void OnCommentClick(object sender, RoutedEventArgs e) =>
        ViewModel.CommentOnSelectionCommand.Execute(ViewModel.IsMarkdownMode ? MarkdownBox.SelectedText : null);

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsLive && EditorView.CoreWebView2 is { } live) live.ShowPrintUI(CoreWebView2PrintDialogKind.System);
        else if (ViewModel.IsReadOnlyMode && ReadOnlyView.CoreWebView2 is { } readOnly) readOnly.ShowPrintUI(CoreWebView2PrintDialogKind.System);
        else ViewModel.ExportCommand.Execute(ExportFormats.Pdf);
    }

    private void OnNewWindowClick(object sender, RoutedEventArgs e) => DocumentWindows.Open(ViewModel.Id);

    // ── Comments ──

    private static T? Item<T>(object sender) where T : class => (sender as FrameworkElement)?.Tag as T;

    private void OnQuoteClick(object sender, RoutedEventArgs e) => ViewModel.Comments.HighlightCommand.Execute(Item<CommentViewModel>(sender));

    private void OnResolveClick(object sender, RoutedEventArgs e) => ViewModel.Comments.ResolveCommand.Execute(Item<CommentViewModel>(sender));

    private void OnReopenClick(object sender, RoutedEventArgs e) => ViewModel.Comments.ReopenCommand.Execute(Item<CommentViewModel>(sender));

    private void OnEditCommentClick(object sender, RoutedEventArgs e) => ViewModel.Comments.BeginEditCommand.Execute(Item<CommentViewModel>(sender));

    private void OnSaveCommentEditClick(object sender, RoutedEventArgs e) => ViewModel.Comments.SaveEditCommand.Execute(Item<CommentViewModel>(sender));

    private void OnCancelCommentEditClick(object sender, RoutedEventArgs e) => ViewModel.Comments.CancelEditCommand.Execute(Item<CommentViewModel>(sender));

    private void OnDeleteCommentClick(object sender, RoutedEventArgs e) => ViewModel.Comments.DeleteCommand.Execute(Item<CommentViewModel>(sender));

    private void OnReplyClick(object sender, RoutedEventArgs e) => ViewModel.Comments.ReplyCommand.Execute(Item<CommentViewModel>(sender));

    private void OnMentionClick(object sender, ItemClickEventArgs e)
    {
        ViewModel.Comments.InsertMentionCommand.Execute(e.ClickedItem as MentionSuggestion);
        CommentBox.Focus(FocusState.Programmatic);
        CommentBox.SelectionStart = CommentBox.Text.Length;
    }

    // ── Versions ──

    private void OnViewVersionClick(object sender, RoutedEventArgs e) => ViewModel.Versions.ViewCommand.Execute(Item<VersionItemViewModel>(sender));

    private void OnRestoreVersionClick(object sender, RoutedEventArgs e) => ViewModel.Versions.RestoreCommand.Execute(Item<VersionItemViewModel>(sender));

    private void OnRestoreViewedClick(object sender, RoutedEventArgs e) => ViewModel.Versions.RestoreCommand.Execute(ViewModel.Versions.Viewing);

    // ── x:Bind helpers ──

    public static bool And(bool a, bool b) => a && b;

    public static Visibility Show(bool a, bool b) => a && b ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Comments and Versions share the side column; Comments wins when both are on.</summary>
    public static Visibility VersionsVisible(bool showVersions, bool showComments) =>
        showVersions && !showComments ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility WhenNull(object? value) => value is null ? Visibility.Visible : Visibility.Collapsed;

    public static bool IsLoading(EditorMode mode) => mode == EditorMode.Loading;

    public static bool NotSavedLive(SaveStatus status, bool isLive) => isLive && status == SaveStatus.NotSaved;

    public static string ModeTitle(EditorMode mode) => mode switch
    {
        EditorMode.Markdown => "Editing as Markdown",
        EditorMode.ReadOnly => "Read-only",
        _ => "",
    };

    public static string OthersWarning(string? othersText) =>
        (othersText ?? "Someone else has this document open.") + " Saving Markdown can replace what they type at the same time.";

    public static double ResolvedOpacity(bool resolved) => resolved ? 0.6 : 1.0;

    public static double QuoteOpacity(bool found) => found ? 1.0 : 0.5;

    public static string AtHandle(string handle) => " @" + handle;

    public static string VersionTitle(VersionItemViewModel? version) => version?.Label ?? "";

    public static Brush DiffBrush(DiffKind kind) => kind switch
    {
        DiffKind.Added => new SolidColorBrush(ColorHelper.FromArgb(255, 22, 163, 74)),
        DiffKind.Removed => new SolidColorBrush(ColorHelper.FromArgb(255, 220, 38, 38)),
        _ => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };
}
