using System.Text;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.Documents;

/// <summary>Export formats (spec §7.10).</summary>
public static class ExportFormats
{
    public const string Markdown = "md";
    public const string Html = "html";
    public const string Pdf = "pdf";
}

/// <summary>
/// Actions shared by the workspace, the editor and folder menus: share, export (Markdown/HTML
/// files, PDF and folder zips as jobs), and Create from… (spec §7.6, §7.9, §7.10, §9).
/// </summary>
public sealed class DocumentActions(
    DocumentsClient documents,
    JobsClient jobs,
    IShareDialogService share,
    IFilePicker files,
    ILauncher launcher,
    INavigationService navigation)
{
    public Task ShareDocumentAsync(string id, string title) => share.ShowAsync(new ShareTarget("documents", id, title));

    public Task ShareFolderAsync(string id, string name) => share.ShowAsync(new ShareTarget("doc-folders", id, name));

    /// <summary>Create from… with the whole document.</summary>
    public void CreateFromDocument(string id, string? title) =>
        navigation.NavigateTo(Pages.CreateFrom, CreateFromSource.Document(id, title));

    /// <summary>Create from… with the selected text.</summary>
    public void CreateFromSelection(string text, string documentId) =>
        navigation.NavigateTo(Pages.CreateFrom, CreateFromSource.Selection(text, documentId));

    /// <summary>
    /// Exports a document. Markdown and HTML are saved where the person chooses; PDF is a job
    /// whose fresh 24-hour download link opens in the browser. Returns a status line, or null
    /// when cancelled.
    /// </summary>
    public async Task<string?> ExportDocumentAsync(string id, string title, string format, CancellationToken ct = default)
    {
        var export = await documents.ExportAsync(id, format, false, ct);
        if (export.Queued is { } queued)
            return await FollowJobAsync(queued.ExportId, "PDF", ct);

        var extension = format == ExportFormats.Html ? ".html" : ".md";
        var name = SafeFileName(export.FileName is { Length: > 0 } f ? Path.GetFileNameWithoutExtension(f) : title) + extension;
        var stream = await files.PickSaveAsync(name, extension);
        if (stream is null) return null;
        await using (stream)
            await stream.WriteAsync(export.Content ?? Encoding.UTF8.GetBytes(""), ct);
        return $"Exported “{title}” as {(format == ExportFormats.Html ? "HTML" : "Markdown")}.";
    }

    /// <summary>Exports a folder as a zip of Markdown (a job), then opens the download.</summary>
    public async Task<string?> ExportFolderAsync(string id, string name, CancellationToken ct = default)
    {
        var started = await documents.ExportFolderAsync(id, ExportFormats.Markdown, ct);
        return await FollowJobAsync(started.Queued.ExportId, $"“{name}”", ct);
    }

    private async Task<string> FollowJobAsync(string exportId, string what, CancellationToken ct)
    {
        var job = await jobs.WaitAsync(exportId, isImport: false, TimeSpan.FromMinutes(10), ct);
        if (job.Status != "ready" || string.IsNullOrEmpty(job.DownloadUrl))
        {
            if (job.Status == "failed")
                throw new ApiException(System.Net.HttpStatusCode.InternalServerError, "export_failed",
                    $"The export of {what} failed. Try again later.");
            return $"The export of {what} is still being prepared. You'll get a notification when it's ready.";
        }
        // Each read of the export mints a fresh download link; open it now.
        await launcher.OpenAsync(new Uri(job.DownloadUrl));
        return $"The export of {what} is ready and downloading in your browser.";
    }

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "document" : cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }
}
