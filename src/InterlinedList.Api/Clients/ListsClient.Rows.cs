using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

public sealed partial class ListsClient
{
    public const int MaxBatch = 500;

    /// <summary>A page of rows (keyset with a cursor, or numbered with an offset).</summary>
    public Task<Page<ListRow>> GetRowsAsync(string listId, RowsQuery query, CancellationToken ct = default) =>
        api.GetAsync<Page<ListRow>>($"/v1/lists/{listId}/rows", new RequestOptions { Query = query.ToQuery() }, ct);

    public Task<ListRow> GetRowAsync(string listId, string rowId, CancellationToken ct = default) =>
        api.GetAsync<ListRow>($"/v1/lists/{listId}/rows/{rowId}", null, ct);

    /// <summary>
    /// Adds a row. <c>after_id</c> is ignored by the server today, so to insert at a position
    /// create the row and then call <see cref="MoveRowAsync"/>.
    /// </summary>
    public Task<ListRow> CreateRowAsync(string listId, IReadOnlyDictionary<string, JsonElement> data, CancellationToken ct = default) =>
        api.PostAsync<ListRow>($"/v1/lists/{listId}/rows", new { data }, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>Adds up to 500 rows in one all-or-nothing request (<c>Idempotency-Key</c> required; reuse it on retry).</summary>
    public Task<RowsBatchResult> CreateRowsAsync(string listId, IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> rows,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (rows.Count > MaxBatch) throw new ArgumentException($"At most {MaxBatch} rows per batch.", nameof(rows));
        return api.PostAsync<RowsBatchResult>($"/v1/lists/{listId}/rows:batch", new { rows },
            new RequestOptions { IdempotencyKey = idempotencyKey }, ct);
    }

    /// <summary>Deletes up to 500 rows (restorable one by one).</summary>
    public Task<RowsBatchDeleteResult> DeleteRowsAsync(string listId, IReadOnlyList<string> rowIds, CancellationToken ct = default)
    {
        if (rowIds.Count > MaxBatch) throw new ArgumentException($"At most {MaxBatch} rows per batch.", nameof(rowIds));
        return api.PostAsync<RowsBatchDeleteResult>($"/v1/lists/{listId}/rows:batch-delete", new { row_ids = rowIds }, null, ct);
    }

    /// <summary>
    /// Field-level merge: sends <c>{changes, expect}</c> with <c>If-Match: W/"{version}"</c>. A stale
    /// version still applies when every changed key is unchanged on the server or equals
    /// <paramref name="expect"/>; otherwise the result carries the conflict (<c>conflicts</c>, <c>current</c>).
    /// </summary>
    public async Task<RowSaveResult> UpdateRowAsync(string listId, string rowId, IReadOnlyDictionary<string, JsonElement> changes,
        IReadOnlyDictionary<string, JsonElement>? expect, long? version, CancellationToken ct = default)
    {
        var body = new RowPatch { Changes = new(changes), Expect = expect is null ? null : new(expect) };
        try
        {
            var row = await api.PatchAsync<ListRow>($"/v1/lists/{listId}/rows/{rowId}", body,
                new RequestOptions { IfMatch = version is { } v ? ETagValue.Weak(v.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null }, ct).ConfigureAwait(false);
            return new RowSaveResult(row, null);
        }
        catch (ApiException e) when (e.Is(ErrorCodes.VersionConflict) && Conflict(e) is { } conflict)
        {
            return new RowSaveResult(null, conflict);
        }
    }

    /// <summary>The <c>RowVersionConflict</c> in a 409's details, if present.</summary>
    public static RowVersionConflict? Conflict(ApiException e)
    {
        if (e.Details is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty("current", out _)) return null;
        return d.Deserialize<RowVersionConflict>(IlJson.Options);
    }

    public Task DeleteRowAsync(string listId, string rowId, long? version = null, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}/rows/{rowId}",
            new RequestOptions { IfMatch = version is { } v ? ETagValue.Weak(v.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null }, ct);

    public Task<ListRow> RestoreRowAsync(string listId, string rowId, CancellationToken ct = default) =>
        api.PostAsync<ListRow>($"/v1/lists/{listId}/rows/{rowId}/restore", new { }, null, ct);

    /// <summary>Moves a row after <paramref name="afterId"/> or before <paramref name="beforeId"/> (bumps its version).</summary>
    public async Task<RowSaveResult> MoveRowAsync(string listId, string rowId, string? afterId, string? beforeId, long? version = null, CancellationToken ct = default)
    {
        try
        {
            var row = await api.PutAsync<ListRow>($"/v1/lists/{listId}/rows/{rowId}/position",
                new Dictionary<string, object?> { ["after_id"] = afterId, ["before_id"] = beforeId },
                new RequestOptions { IfMatch = version is { } v ? ETagValue.Weak(v.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null }, ct).ConfigureAwait(false);
            return new RowSaveResult(row, null);
        }
        catch (ApiException e) when (e.Is(ErrorCodes.VersionConflict) && Conflict(e) is { } conflict)
        {
            return new RowSaveResult(null, conflict);
        }
    }

    public Task<Page<RowHistoryEntry>> GetRowHistoryAsync(string listId, string rowId, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<RowHistoryEntry>($"/v1/lists/{listId}/rows/{rowId}/history", page, null, ct);

    /// <summary>Restores the row's data to the snapshot recorded at <paramref name="version"/>.</summary>
    public Task<ListRow> RestoreRowVersionAsync(string listId, string rowId, long version, CancellationToken ct = default) =>
        api.PostAsync<ListRow>($"/v1/lists/{listId}/rows/{rowId}/history/{version}/restore", new { }, null, ct);

    // ── Comments ──

    public Task<DataList<RowComment>> GetCommentsAsync(string listId, string rowId, CancellationToken ct = default) =>
        api.GetAsync<DataList<RowComment>>($"/v1/lists/{listId}/rows/{rowId}/comments", null, ct);

    /// <summary>Adds a comment; <c>@handle</c> mentions in the body notify those people.</summary>
    public Task<RowComment> AddCommentAsync(string listId, string rowId, string body, string? parentId = null, CancellationToken ct = default) =>
        api.PostAsync<RowComment>($"/v1/lists/{listId}/rows/{rowId}/comments", new { body, parent_id = parentId },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    public Task<RowComment> EditCommentAsync(string listId, string rowId, string commentId, string body, CancellationToken ct = default) =>
        api.PatchAsync<RowComment>($"/v1/lists/{listId}/rows/{rowId}/comments/{commentId}", new { body }, null, ct);

    public Task DeleteCommentAsync(string listId, string rowId, string commentId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}/rows/{rowId}/comments/{commentId}", null, ct);
}
