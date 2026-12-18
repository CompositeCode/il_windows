using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Exports and imports (spec §10.9). Each export read mints a fresh 24-hour download URL.</summary>
public sealed class JobsClient(ApiClient api)
{
    public Task<ExportStarted> StartExportAsync(IEnumerable<string> kinds, string format, string scope, bool includePlatformBundle, CancellationToken ct = default) =>
        api.PostAsync<ExportStarted>("/v1/exports", new
        {
            kinds = kinds.ToList(),
            format,
            scope,
            include_platform_bundle = includePlatformBundle,
        }, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    public Task<Page<Job>> ListExportsAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Job>("/v1/exports", page, null, ct);

    public Task<ExportCounts> GetExportCountsAsync(string scope, CancellationToken ct = default) =>
        api.GetAsync<ExportCounts>("/v1/exports/counts", RequestOptions.WithQuery(("scope", scope)), ct);

    public Task<Job> GetExportAsync(string exportId, CancellationToken ct = default) =>
        api.GetAsync<Job>($"/v1/exports/{exportId}", null, ct);

    public Task<ImportStarted> StartImportAsync(string kind, string mediaId, CancellationToken ct = default) =>
        api.PostAsync<ImportStarted>("/v1/imports", new { kind, media_id = mediaId }, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    public Task<Job> GetImportAsync(string importId, CancellationToken ct = default) =>
        api.GetAsync<Job>($"/v1/imports/{importId}", null, ct);

    /// <summary>Polls an export or import until it finishes.</summary>
    public async Task<Job> WaitAsync(string id, bool isImport, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromMinutes(10));
        var delay = TimeSpan.FromMilliseconds(500);
        while (true)
        {
            var job = isImport ? await GetImportAsync(id, ct).ConfigureAwait(false) : await GetExportAsync(id, ct).ConfigureAwait(false);
            if (job.Status is "ready" or "done" or "failed" || DateTimeOffset.UtcNow > deadline) return job;
            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(5000, delay.TotalMilliseconds * 1.5));
        }
    }
}
