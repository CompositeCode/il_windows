using InterlinedList.App.Views.Social;
using InterlinedList.Presentation.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;

namespace InterlinedList.App.Views
{
    public static partial class PageRegistry
    {
        static partial void RegisterSocial(Dictionary<string, Type> map)
        {
            map[Pages.Blog] = typeof(BlogPage);
            map[Pages.BlogPost] = typeof(BlogPostPage);
            map[Pages.Notifications] = typeof(NotificationsPage);
            map[Pages.Search] = typeof(SearchPage);
            map[Pages.Profile] = typeof(ProfilePage);
        }
    }
}

namespace InterlinedList.App.Views.Social
{
    /// <summary>An http(s) URL string to a BitmapImage (null for anything else).</summary>
    public sealed class UrlToImageConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, string language) =>
            value is string { Length: > 0 } s && Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
                ? new BitmapImage(uri)
                : null;

        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    /// <summary>Numbers (and anything else) as text, for counts in Runs.</summary>
    public sealed class ToTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            System.Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture) ?? "";

        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    internal static class Ui
    {
        public static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>The data item behind a clicked button (bound with <c>Tag="{x:Bind}"</c>).</summary>
        public static T? ItemOf<T>(object sender) where T : class =>
            (sender as FrameworkElement)?.Tag as T ?? (sender as FrameworkElement)?.DataContext as T;
    }
}
