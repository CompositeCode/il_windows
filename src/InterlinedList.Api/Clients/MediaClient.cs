using System.Net.Http.Headers;
using InterlinedList.Api.Http;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Media uploads (spec §5.5): start → multipart POST to the presigned URL (fields first, file
/// last) → processing. There's no completion call.
/// </summary>
public sealed class MediaClient(ApiClient api, IHttpClientFactory? httpFactory = null)
{
    public Task<MediaUpload> StartUploadAsync(string kind, string contentType, long bytes, string purpose, CancellationToken ct = default) =>
        api.PostAsync<MediaUpload>("/v1/media/uploads", new { kind, content_type = contentType, bytes, purpose }, null, ct);

    public Task<Media> GetAsync(string mediaId, CancellationToken ct = default) =>
        api.GetAsync<Media>($"/v1/media/{mediaId}", null, ct);

    public Task<Media> SetAltTextAsync(string mediaId, string? altText, CancellationToken ct = default) =>
        api.PatchAsync<Media>($"/v1/media/{mediaId}", new Dictionary<string, object?> { ["alt_text"] = altText }, null, ct);

    /// <summary>Suggests alt text (Standard). Use this rather than <c>ai/preview</c> with <c>alt_text</c>.</summary>
    public Task<System.Text.Json.JsonElement> SuggestAltTextAsync(string mediaId, CancellationToken ct = default) =>
        api.PostAsync<System.Text.Json.JsonElement>($"/v1/media/{mediaId}/alt-text:suggest", new { }, null, ct);

    public Task<MediaCookies> GetCookiesAsync(CancellationToken ct = default) =>
        api.PostAsync<MediaCookies>("/v1/media/cookies", new { }, null, ct);

    /// <summary>Uploads the bytes to the presigned URL. Reports progress from 0 to 1.</summary>
    public async Task UploadToPresignedAsync(MediaUpload upload, Stream content, string fileName, string contentType,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (k, v) in upload.Upload.Fields) form.Add(new StringContent(v), k);
        var file = new ProgressStreamContent(content, progress);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);

        using var http = httpFactory?.CreateClient("uploads") ?? new HttpClient();
        using var response = await http.PostAsync(upload.Upload.Url, form, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(response.StatusCode, "upload_failed", $"The upload failed ({(int)response.StatusCode}).");
        progress?.Report(1);
    }

    /// <summary>Polls until the media is ready (or failed). Images/videos also get <c>media.ready</c> over realtime.</summary>
    public async Task<Media> WaitUntilReadyAsync(string mediaId, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromMinutes(5));
        var delay = TimeSpan.FromMilliseconds(500);
        while (true)
        {
            var media = await GetAsync(mediaId, ct).ConfigureAwait(false);
            if (media.Status is "ready" or "failed" or "quarantined") return media;
            if (DateTimeOffset.UtcNow > deadline) return media;
            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(5000, delay.TotalMilliseconds * 1.5));
        }
    }

    private sealed class ProgressStreamContent(Stream source, IProgress<double>? progress) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            var buffer = new byte[81920];
            long sent = 0;
            long total = source.CanSeek ? source.Length : -1;
            int read;
            while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                sent += read;
                if (total > 0) progress?.Report(Math.Min(0.99, (double)sent / total));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = source.CanSeek ? source.Length : -1;
            return source.CanSeek;
        }
    }
}
