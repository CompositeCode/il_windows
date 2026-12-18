using System.Collections.Concurrent;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.Support;

/// <summary>Dialogs answered from a script; every shown dialog is recorded.</summary>
public sealed class ScriptedDialogs : IDialogService
{
    public ConcurrentQueue<object?> Answers { get; } = new();
    public List<string> Shown { get; } = new();

    public void Answer(params object?[] answers)
    {
        foreach (var a in answers) Answers.Enqueue(a);
    }

    public Task ShowMessageAsync(string title, string message)
    {
        lock (Shown) Shown.Add($"{title}: {message}");
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "OK", string cancelText = "Cancel", bool destructive = false)
    {
        lock (Shown) Shown.Add($"{title}: {message}");
        return Task.FromResult(!Answers.TryDequeue(out var a) || a is not false);
    }

    public Task<string?> PromptAsync(string title, string message, string? placeholder = null, bool secret = false)
    {
        lock (Shown) Shown.Add($"{title}: {message}");
        return Task.FromResult(Answers.TryDequeue(out var a) ? a as string : null);
    }
}

public sealed class RecordingLauncher : ILauncher
{
    public List<Uri> Opened { get; } = new();
    public Task OpenAsync(Uri uri) { lock (Opened) Opened.Add(uri); return Task.CompletedTask; }
}

public sealed class RecordingNotifier : INotifier
{
    public List<(string Title, string Body, string? Route)> Toasts { get; } = new();
    public void Show(string title, string body, string? route = null) { lock (Toasts) Toasts.Add((title, body, route)); }
}

public sealed class FakeClipboard : IClipboard
{
    public string? Text { get; private set; }
    public void SetText(string text) => Text = text;
}

/// <summary>Returns queued files; saved files land in memory.</summary>
public sealed class FakeFilePicker : IFilePicker
{
    public Queue<IReadOnlyList<PickedFile>> Picks { get; } = new();
    public Dictionary<string, byte[]> Saved { get; } = new();

    public void QueueFile(string name, byte[] content, string? contentType = null) =>
        Picks.Enqueue([new PickedFile(name, contentType ?? MediaUploader.ContentTypeFor(name), content.Length, () => new MemoryStream(content))]);

    public Task<IReadOnlyList<PickedFile>> PickFilesAsync(IReadOnlyList<string> extensions, bool multiple) =>
        Task.FromResult(Picks.Count > 0 ? Picks.Dequeue() : (IReadOnlyList<PickedFile>)Array.Empty<PickedFile>());

    public Task<Stream?> PickSaveAsync(string suggestedName, string extension)
    {
        var ms = new SavingStream(bytes => Saved[suggestedName] = bytes);
        return Task.FromResult<Stream?>(ms);
    }

    private sealed class SavingStream(Action<byte[]> onClose) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) onClose(ToArray());
            base.Dispose(disposing);
        }
    }
}

public sealed class RecordingShareDialog : IShareDialogService
{
    public List<ShareTarget> Opened { get; } = new();
    public Task ShowAsync(ShareTarget target) { Opened.Add(target); return Task.CompletedTask; }
}
