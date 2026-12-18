namespace InterlinedList.Presentation.Services;

/// <summary>Runs work on the UI thread. The WinUI app wraps DispatcherQueue; tests run inline.</summary>
public interface IDispatcher
{
    void Post(Action action);
}

public sealed class InlineDispatcher : IDispatcher
{
    public void Post(Action action) => action();
}

/// <summary>Dialogs. Implemented with ContentDialog in the app and scripted in tests.</summary>
public interface IDialogService
{
    Task ShowMessageAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel", bool destructive = false);
    /// <summary>Asks for a line of text; null when cancelled.</summary>
    Task<string?> PromptAsync(string title, string message, string? placeholder = null, bool secret = false);
}

/// <summary>Opens URLs in the default browser.</summary>
public interface ILauncher
{
    Task OpenAsync(Uri uri);
}

public interface IClipboard
{
    void SetText(string text);
}

/// <summary>Windows toasts in the app; recorded in tests.</summary>
public interface INotifier
{
    void Show(string title, string body, string? route = null);
}

public sealed record PickedFile(string Name, string ContentType, long Size, Func<Stream> Open);

public interface IFilePicker
{
    Task<IReadOnlyList<PickedFile>> PickFilesAsync(IReadOnlyList<string> extensions, bool multiple);
    /// <summary>Asks where to save; returns a writable stream or null when cancelled.</summary>
    Task<Stream?> PickSaveAsync(string suggestedName, string extension);
}
