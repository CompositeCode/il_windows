using System.Globalization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

public sealed partial class ListsClient
{
    private static RequestOptions SchemaMatch(long? schemaVersion, RequestOptions? options = null) =>
        (options ?? new RequestOptions()) with
        {
            IfMatch = schemaVersion is { } v ? ETagValue.Weak(v.ToString(CultureInfo.InvariantCulture)) : null,
        };

    // ── Fields (writes send If-Match: W/"{schema_version}") ──

    public Task<FieldList> GetFieldsAsync(string listId, bool includeArchived = false, CancellationToken ct = default) =>
        api.GetAsync<FieldList>($"/v1/lists/{listId}/fields", RequestOptions.WithQuery(("include_archived", includeArchived ? "true" : null)), ct);

    /// <summary>Adds a field. <c>409 field_exists</c> when the key is taken (archived fields included: restore instead).</summary>
    public Task<Field> AddFieldAsync(string listId, Field field, long? schemaVersion, CancellationToken ct = default) =>
        api.PostAsync<Field>($"/v1/lists/{listId}/fields", field, SchemaMatch(schemaVersion), ct);

    /// <summary>
    /// Changes a field (only the keys given; null clears). With <paramref name="dryRun"/> nothing is
    /// saved and the result lists the rows whose values won't fit (data is never rewritten).
    /// </summary>
    public Task<FieldTypeCheckResult> UpdateFieldAsync(string listId, string key, IReadOnlyDictionary<string, object?> changes,
        long? schemaVersion, bool dryRun = false, CancellationToken ct = default) =>
        api.PatchAsync<FieldTypeCheckResult>($"/v1/lists/{listId}/fields/{key}", changes,
            SchemaMatch(schemaVersion, RequestOptions.WithQuery(("dry_run", dryRun ? "true" : null))), ct);

    /// <summary>Archives a field (values kept 30 days; restorable).</summary>
    public Task ArchiveFieldAsync(string listId, string key, long? schemaVersion, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}/fields/{key}", SchemaMatch(schemaVersion), ct);

    public Task<Field> RestoreFieldAsync(string listId, string key, long? schemaVersion, CancellationToken ct = default) =>
        api.PostAsync<Field>($"/v1/lists/{listId}/fields/{key}/restore", new { }, SchemaMatch(schemaVersion), ct);

    public async Task<List<Field>> ReorderFieldsAsync(string listId, IReadOnlyList<string> keys, long? schemaVersion, CancellationToken ct = default) =>
        (await api.PutAsync<FieldOrderResponse>($"/v1/lists/{listId}/fields:order", new { keys }, SchemaMatch(schemaVersion), ct).ConfigureAwait(false)).Data;

    // ── Views ──

    public Task<ViewsResponse> GetViewsAsync(string listId, CancellationToken ct = default) =>
        api.GetAsync<ViewsResponse>($"/v1/lists/{listId}/views", null, ct);

    /// <summary>Creates a view; <c>scope: shared</c> needs manager+.</summary>
    public Task<View> CreateViewAsync(string listId, ViewInput view, CancellationToken ct = default) =>
        api.PostAsync<View>($"/v1/lists/{listId}/views", view, null, ct);

    public Task<View> UpdateViewAsync(string listId, string viewId, ViewInput changes, CancellationToken ct = default) =>
        api.PatchAsync<View>($"/v1/lists/{listId}/views/{viewId}", changes, null, ct);

    public Task DeleteViewAsync(string listId, string viewId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/lists/{listId}/views/{viewId}", null, ct);

    /// <summary>Copies a view into a personal view I can change.</summary>
    public Task<View> ForkViewAsync(string listId, string viewId, CancellationToken ct = default) =>
        api.PostAsync<View>($"/v1/lists/{listId}/views/{viewId}/fork", new { }, null, ct);

    /// <summary>Sets my last/default view. Null keeps the stored value (a preference can't be cleared).</summary>
    public Task SetViewPrefsAsync(string listId, string? lastViewId, string? defaultViewId, CancellationToken ct = default) =>
        api.PutAsync<System.Text.Json.JsonElement>($"/v1/lists/{listId}/views/prefs", new { last_view_id = lastViewId, default_view_id = defaultViewId }, null, ct);
}
