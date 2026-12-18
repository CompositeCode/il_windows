using System.ComponentModel;
using InterlinedList.App.Services;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;

namespace InterlinedList.App.Views.SettingsSections;

/// <summary>Small helpers the Settings sections share.</summary>
internal static class SettingsUi
{
    /// <summary>
    /// Two-way binds a ComboBox of <see cref="Choice"/>s to a string property on a view model
    /// (a typed SelectedValue can't be x:Bound two-way without a converter).
    /// </summary>
    public static void BindChoice(ComboBox box, IReadOnlyList<Choice> choices, INotifyPropertyChanged vm, string property,
        Func<string?> get, Action<string> set)
    {
        box.ItemsSource = choices;
        box.DisplayMemberPath = nameof(Choice.Label);
        var updating = false;
        void Pull()
        {
            updating = true;
            box.SelectedItem = choices.FirstOrDefault(c => c.Value == get());
            updating = false;
        }
        Pull();
        box.SelectionChanged += (_, _) =>
        {
            if (!updating && box.SelectedItem is Choice c && c.Value != get()) set(c.Value);
        };
        Track(box, vm, property, Pull);
    }

    /// <summary>Follows a view-model property only while the control is loaded (view models are singletons).</summary>
    public static void Track(FrameworkElement element, INotifyPropertyChanged vm, string property, Action onChanged)
    {
        PropertyChangedEventHandler handler = (_, e) => { if (e.PropertyName == property) onChanged(); };
        element.Loaded += (_, _) => { vm.PropertyChanged -= handler; vm.PropertyChanged += handler; onChanged(); };
        element.Unloaded += (_, _) => vm.PropertyChanged -= handler;
    }

    /// <summary>
    /// x:Bind listens to the (singleton) view model; stop while the section isn't shown and
    /// catch up when it is again.
    /// </summary>
    public static void TrackBindings(FrameworkElement element, Action update, Action stop)
    {
        element.Loaded += (_, _) => update();
        element.Unloaded += (_, _) => stop();
    }

    /// <summary>Two-way binds RadioButtons of <see cref="Choice"/>s to a string property.</summary>
    public static void BindChoice(RadioButtons radios, IReadOnlyList<Choice> choices, INotifyPropertyChanged vm, string property,
        Func<string?> get, Action<string> set)
    {
        radios.ItemsSource = choices.Select(c => c.Label).ToList();
        var updating = false;
        void Pull()
        {
            updating = true;
            radios.SelectedIndex = choices.ToList().FindIndex(c => c.Value == get());
            updating = false;
        }
        Pull();
        radios.SelectionChanged += (_, _) =>
        {
            if (!updating && radios.SelectedIndex >= 0 && choices[radios.SelectedIndex].Value != get()) set(choices[radios.SelectedIndex].Value);
        };
        Track(radios, vm, property, Pull);
    }

    /// <summary>An image from a URL, or null.</summary>
    public static ImageSource? ImageFrom(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;

    /// <summary>Renders a QR code (for the otpauth URI) locally; nothing leaves the PC.</summary>
    public static async Task<ImageSource?> QrCodeAsync(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var png = PngByteQRCodeHelper.GetQRCode(text, QRCodeGenerator.ECCLevel.Q, 8);
        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        await image.SetSourceAsync(stream.AsRandomAccessStream());
        return image;
    }

    /// <summary>Shows a ContentDialog through the app's dialog service (one at a time).</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, XamlRoot? root)
    {
        if (App.Services.GetService<IDialogService>() is DialogService service) return await service.ShowAsync(dialog);
        dialog.XamlRoot = root;
        return await dialog.ShowAsync();
    }

    public static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
