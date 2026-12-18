using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Services;

/// <summary>Shared upload flow for the composer, editor, list cells, profile and blog hero (spec §11).</summary>
public sealed class MediaUploader(MediaClient media, AppSession session)
{
    public static string KindFor(string contentType) =>
        contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image"
        : contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "video" : "file";

    public static string ContentTypeFor(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".csv" => "text/csv",
        ".tsv" => "text/tab-separated-values",
        ".zip" => "application/zip",
        ".car" => "application/vnd.ipld.car",
        ".gz" or ".tgz" => "application/gzip",
        ".md" => "text/markdown",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };

    /// <summary>Checks type and size against <c>/v1/limits</c> before uploading; null when OK.</summary>
    public string? Validate(PickedFile file)
    {
        var limits = session.Limits?.Limits;
        if (limits is null) return null;
        var kind = KindFor(file.ContentType);
        if (kind == "image" && limits.ImageMaxBytes > 0 && file.Size > limits.ImageMaxBytes)
            return $"{file.Name} is larger than {limits.ImageMaxBytes / 1_000_000:0} MB.";
        if (kind == "video" && limits.VideoMaxBytes > 0 && file.Size > limits.VideoMaxBytes)
            return $"{file.Name} is larger than {limits.VideoMaxBytes / 1_000_000:0} MB.";
        return null;
    }

    /// <summary>Uploads a file and returns its media id once processing finishes (or for files, once uploaded).</summary>
    public async Task<Media> UploadAsync(PickedFile file, string purpose, IProgress<double>? progress = null,
        bool waitForReady = true, CancellationToken ct = default)
    {
        var kind = KindFor(file.ContentType);
        var upload = await media.StartUploadAsync(kind, file.ContentType, file.Size, purpose, ct);
        await using (var stream = file.Open())
            await media.UploadToPresignedAsync(upload, stream, file.Name, file.ContentType, progress, ct);
        if (!waitForReady) return await media.GetAsync(upload.MediaId, ct);
        return await media.WaitUntilReadyAsync(upload.MediaId, null, ct);
    }
}
