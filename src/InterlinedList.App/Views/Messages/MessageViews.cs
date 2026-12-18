using System.Globalization;
using InterlinedList.App.Converters;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace InterlinedList.App.Views.Messages;

/// <summary>Small x:Bind functions shared by the Messages views.</summary>
public static class MessageViews
{
    public static string Count(long value) => value <= 0 ? "" : value.ToString("N0", CultureInfo.CurrentCulture);

    public static string When(DateTimeOffset value) => RelativeTimeConverter.Format(value, DateTimeOffset.UtcNow);

    public static string DigGlyph(bool dug) => dug ? "" : "";           // HeartFill / Heart

    public static string BookmarkGlyph(bool saved) => saved ? "" : "";   // FavoriteStarFill / FavoriteStar

    public static string DigLabel(bool dug) => dug ? "Undo I Dig!" : "I Dig!";

    public static string PushLabel(bool pushed) => pushed ? "Unpush" : "Push";

    public static string BookmarkLabel(bool saved) => saved ? "Remove bookmark" : "Bookmark";

    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowObject(object? value) => value is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The split warning: the server's "Auto-threads as N parts" when known, else the tightest limit.</summary>
    public static string SplitText(string? summary, string? tightest) =>
        !string.IsNullOrEmpty(summary) ? summary!
        : $"Longer than {tightest ?? "a cross-post target allows"}; it will be split into a thread there.";

    public static bool HasText(string? value) => !string.IsNullOrEmpty(value);

    public static ImageSource? Image(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;

    public static Brush Highlight(bool on) =>
        (Brush)Application.Current.Resources[on ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];

    public static Brush CounterBrush(bool over) =>
        (Brush)Application.Current.Resources[over ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"];

    public static double Percent(double progress) => Math.Clamp(progress * 100, 0, 100);

    public static string ScheduledText(DateTimeOffset? when) =>
        when is { } t ? "Scheduled for " + t.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) : "";
}
