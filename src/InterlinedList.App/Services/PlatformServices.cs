using InterlinedList.Presentation.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace InterlinedList.App.Services;

public sealed class WinUIDispatcher : IDispatcher
{
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();

    public void Post(Action action)
    {
        if (_queue.HasThreadAccess) action();
        else _queue.TryEnqueue(() => action());
    }
}

/// <summary>ContentDialog-based dialogs on the main window.</summary>
public sealed class DialogService : IDialogService
{
    private readonly SemaphoreSlim _one = new(1, 1); // only one ContentDialog may be open

    private static XamlRoot? Root => App.Current?.Window?.Content?.XamlRoot;

    public async Task ShowMessageAsync(string title, string message)
    {
        await ShowAsync(new ContentDialog { Title = title, Content = Wrap(message), CloseButtonText = "OK" });
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel", bool destructive = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = Wrap(message),
            PrimaryButtonText = confirmText,
            CloseButtonText = cancelText,
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    public async Task<string?> PromptAsync(string title, string message, string? placeholder = null, bool secret = false)
    {
        Control input = secret
            ? new PasswordBox { PlaceholderText = placeholder ?? "" }
            : new TextBox { PlaceholderText = placeholder ?? "" };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Wrap(message));
        panel.Children.Add(input);
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ShowAsync(dialog) != ContentDialogResult.Primary) return null;
        return input is PasswordBox pb ? pb.Password : ((TextBox)input).Text;
    }

    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        await _one.WaitAsync();
        try
        {
            dialog.XamlRoot = Root;
            dialog.Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style;
            return await dialog.ShowAsync();
        }
        finally
        {
            _one.Release();
        }
    }

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}

public sealed class Launcher : ILauncher
{
    public async Task OpenAsync(Uri uri) => await Windows.System.Launcher.LaunchUriAsync(uri);
}

public sealed class ClipboardService : IClipboard
{
    public void SetText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}

/// <summary>Windows toasts (AppNotification). Clicking one opens its route in the app.</summary>
public sealed class ToastNotifier : INotifier
{
    public void Show(string title, string body, string? route = null)
    {
        try
        {
            var builder = new AppNotificationBuilder().AddText(title).AddText(body);
            if (route is not null) builder.AddArgument("route", route);
            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception)
        {
            // Notifications unavailable (for example, disabled by policy).
        }
    }
}

/// <summary>File pickers, initialised with the main window handle (unpackaged apps need this).</summary>
public sealed class FilePickerService : IFilePicker
{
    public async Task<IReadOnlyList<PickedFile>> PickFilesAsync(IReadOnlyList<string> extensions, bool multiple)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var e in extensions.Count > 0 ? extensions : ["*"]) picker.FileTypeFilter.Add(e);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Current!.Window!.Handle);
        var files = multiple
            ? (await picker.PickMultipleFilesAsync()).ToList()
            : [await picker.PickSingleFileAsync()];
        var result = new List<PickedFile>();
        foreach (var f in files.Where(f => f is not null))
        {
            var props = await f.GetBasicPropertiesAsync();
            var path = f.Path;
            result.Add(new PickedFile(f.Name, string.IsNullOrEmpty(f.ContentType) ? MediaUploader.ContentTypeFor(f.Name) : f.ContentType,
                (long)props.Size, () => File.OpenRead(path)));
        }
        return result;
    }

    public async Task<Stream?> PickSaveAsync(string suggestedName, string extension)
    {
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName) };
        picker.FileTypeChoices.Add(extension.TrimStart('.').ToUpperInvariant(), [extension.StartsWith('.') ? extension : "." + extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Current!.Window!.Handle);
        var file = await picker.PickSaveFileAsync();
        return file is null ? null : new FileStream(file.Path, FileMode.Create, FileAccess.Write);
    }
}
