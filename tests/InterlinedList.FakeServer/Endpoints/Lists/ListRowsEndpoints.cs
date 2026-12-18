using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>
/// Rows: filter (RuleGroup, evaluated with the client's Core evaluator), one sort key, q,
/// keyset or numbered paging with totals (capped at 10,000), versions with the stale-If-Match
/// field-merge rule, batches, positions, history and comments.
/// </summary>
internal static class ListRowsEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        var state = host.State;

        app.MapGet("/v1/lists/{id}/rows", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var fields = ListsStore.ActiveFields(list);
            var keys = fields.Select(f => f.Key).ToHashSet();
            var query = ctx.Request.Query;

            RuleGroupNode? viewFilter = null;
            string? sort = null;
            if (query["view_id"].ToString() is { Length: > 0 } viewId)
            {
                var view = ListsStore.VisibleViews(list, u).FirstOrDefault(v => v.Id == viewId) ?? throw FakeHttp.Validation("view_id", "not_found");
                viewFilter = RuleGroups.FromModel(view.Config.Filter);
                if (view.Config.Sort is { Count: > 0 } vs) sort = vs[0].Field + ":" + vs[0].Direction;
            }
            RuleGroupNode? filter = null;
            if (query["filter"].ToString() is { Length: > 0 } filterJson)
            {
                try
                {
                    filter = RuleGroups.Parse(filterJson);
                    RuleGroups.Validate(filter, keys);
                }
                catch (RuleGroupFormatException e) when (e.Code == "invalid" && e.Message.Contains("JSON"))
                {
                    throw new FakeHttpException(400, "invalid_request", "filter isn't JSON.");
                }
                catch (RuleGroupFormatException e)
                {
                    throw new FakeHttpException(422, "validation_failed", e.Message, new { fields = new Dictionary<string, string> { [e.Field] = e.Code } });
                }
            }
            if (query["sort"].ToString() is { Length: > 0 } s) sort = s;
            var sortField = "position";
            var desc = false;
            if (sort is not null)
            {
                var parts = sort.Split(':');
                sortField = parts[0];
                desc = parts.Length > 1 && parts[1] == "desc";
                if (sortField is not ("position" or "created_at" or "updated_at") && !keys.Contains(sortField))
                    throw new FakeHttpException(422, "validation_failed", "Unknown sort field.", new { fields = new Dictionary<string, string> { ["sort." + sortField] = "unknown_field" } });
            }
            if (int.TryParse(query["offset"], out var offset) && offset is < 0 or > 10_000)
                throw FakeHttp.Validation("offset", "Use 0 to 10,000.");

            var evaluator = new RuleEvaluator(fields);
            var combined = RuleGroups.And(viewFilter, filter);
            var q = query["q"].ToString();
            var rows = list.LiveRows
                .Where(r => evaluator.Matches(combined, r.Data))
                .Where(r => string.IsNullOrEmpty(q) || r.Data.Any(kv =>
                    fields.FirstOrDefault(f => f.Key == kv.Key) is { } f && FieldValues.Format(f, kv.Value).Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            Comparison<FakeRow> compare = sortField switch
            {
                "position" => (a, b) => string.CompareOrdinal(a.Position, b.Position),
                "created_at" => (a, b) => a.CreatedAt.CompareTo(b.CreatedAt),
                "updated_at" => (a, b) => a.UpdatedAt.CompareTo(b.UpdatedAt),
                _ => (a, b) =>
                {
                    var ae = JsonValues.IsEmpty(a.Data.TryGetValue(sortField, out var av) ? av : null);
                    var be = JsonValues.IsEmpty(b.Data.TryGetValue(sortField, out var bv) ? bv : null);
                    if (ae || be) return ae == be ? 0 : ae ? 1 : -1; // empty values last
                    var c = RuleEvaluator.CompareValues(av, bv);
                    return desc ? -c : c;
                },
            };
            rows.Sort((a, b) =>
            {
                var c = compare(a, b);
                if (sortField is "position" or "created_at" or "updated_at" && desc) c = -c;
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
            });
            return FakeHttp.Page(ctx, rows.Select(r => ListsStore.ToModel(list, r)), 50);
        });

        app.MapGet("/v1/lists/{id}/rows/{rowId}", (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var row = Row(list, rowId);
            return FakeHttp.Json(ListsStore.ToModel(list, row), 200, FakeHttp.ETag(row.Version));
        });

        app.MapPost("/v1/lists/{id}/rows", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var body = await FakeHttp.BodyAsync(ctx);
            var data = body.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                ? d.Deserialize<Dictionary<string, JsonElement>>(IlJson.Options)!
                : throw FakeHttp.Validation("data", "Send the row's values.");
            ListsStore.ApplyDefaults(list, u, data);
            var errors = ListsStore.RowErrors(list, data);
            if (errors.Count > 0) throw ListsStore.RowValidation(errors);
            // after_id is accepted and ignored, like the real API (G39).
            var row = store.AddRow(list, u, data);
            if (list.Source == "github") GitHubEndpoints.CreateIssueForRow(store, list, row);
            host.Realtime.Publish("list/" + list.Id, "row.created", new { row_id = row.Id, version = row.Version });
            return FakeHttp.Json(ListsStore.ToModel(list, row), 201, FakeHttp.ETag(row.Version));
        });

        app.MapPost("/v1/lists/{id}/rows:batch", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var key = ctx.Request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrEmpty(key)) throw FakeHttp.Validation("Idempotency-Key", "Required.");
            var cacheKey = $"{u.Id}:{ctx.Request.Path}:{key}";
            lock (state.Gate)
                if (state.IdempotencyCache.TryGetValue(cacheKey, out var cached))
                {
                    ctx.Response.Headers["Idempotent-Replayed"] = "true";
                    return Results.Content(cached.Body, "application/json", null, cached.Status);
                }
            var list = store.Get(id, u, "editor");
            if (list.Source == "github") throw new FakeHttpException(400, "unsupported_for_source", "GitHub-backed lists add rows one at a time.");
            var body = await FakeHttp.BodyAsync(ctx);
            var rows = body.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.Deserialize<List<Dictionary<string, JsonElement>>>(IlJson.Options)!
                : throw FakeHttp.Validation("rows", "Send rows.");
            if (rows.Count is 0 or > 500) throw FakeHttp.Validation("rows", "Send 1 to 500 rows.");
            foreach (var data in rows) ListsStore.ApplyDefaults(list, u, data);
            var errors = ListsCrudEndpoints.ValidateRows(list, rows.Cast<IReadOnlyDictionary<string, JsonElement>>().ToList());
            if (errors.Count > 0)
                throw new FakeHttpException(422, errors.Any(e => e.Code == "undeclared_key") ? "undeclared_key" : "validation_failed",
                    $"{errors.Count} of {rows.Count} rows aren't valid; nothing was added.",
                    new { rows = errors.Select(e => new { index = e.Index, code = e.Code, fields = e.Fields }) });
            var created = rows.Select(data => store.AddRow(list, u, data)).ToList();
            host.Realtime.Publish("list/" + list.Id, "row.created", new { row_ids = created.Select(c => c.Id).ToList(), count = created.Count });
            var json = JsonSerializer.Serialize(new { data = created.Select(c => ListsStore.ToModel(list, c)).ToList(), count = created.Count }, IlJson.Options);
            lock (state.Gate) state.IdempotencyCache[cacheKey] = (201, json);
            return Results.Content(json, "application/json", null, 201);
        });

        app.MapPost("/v1/lists/{id}/rows:batch-delete", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var ids = (await FakeHttp.BodyAsync(ctx)).StrList("row_ids");
            if (ids.Count is 0 or > 500) throw FakeHttp.Validation("row_ids", "Send 1 to 500 row ids.");
            var deleted = new List<string>();
            foreach (var rowId in ids.Distinct())
            {
                var row = list.Rows.FirstOrDefault(x => x.Id == rowId && !x.Deleted);
                if (row is null) continue;
                row.Deleted = true;
                row.Version++;
                row.UpdatedBy = u.Id;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                store.Record(row, u, "delete", null, null);
                if (list.Source == "github") GitHubEndpoints.SetIssueState(store, list, row, "closed");
                deleted.Add(row.Id);
            }
            if (deleted.Count > 0) host.Realtime.Publish("list/" + list.Id, "row.deleted", new { row_ids = deleted, count = deleted.Count });
            return FakeHttp.Json(new { row_ids = deleted, count = deleted.Count });
        });

        app.MapPatch("/v1/lists/{id}/rows/{rowId}", async (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var row = Row(list, rowId);
            var patch = await FakeHttp.BodyAsync<RowPatch>(ctx);
            var errors = ListsStore.RowErrors(list, Merged(row.Data, patch.Changes), partial: false)
                .Where(e => patch.Changes.ContainsKey(e.Key))
                .ToDictionary(e => e.Key, e => e.Value);
            if (errors.Count > 0) throw ListsStore.RowValidation(errors);
            if (list.Source == "github" && patch.Changes.Keys.FirstOrDefault(k => k is "number" or "url" or "created_at" or "updated_at") is { } ro)
                throw new FakeHttpException(422, "validation_failed", "That field comes from GitHub.", new { fields = new Dictionary<string, string> { [ro] = "read_only" } });

            if (IfMatchVersion(ctx) is { } version && version != row.Version)
            {
                // Stale: each changed key must be unchanged since `version` or equal to `expect`.
                var atVersion = row.History.FirstOrDefault(h => h.Version == version)?.Diff.Snapshot;
                var conflicts = new List<RowConflict>();
                foreach (var (key, mine) in patch.Changes)
                {
                    var theirs = row.Data.TryGetValue(key, out var t) ? t : (JsonElement?)null;
                    JsonElement? baseline = atVersion is not null && atVersion.TryGetValue(key, out var b) ? b : null;
                    JsonElement? expect = patch.Expect is not null && patch.Expect.TryGetValue(key, out var e) ? e : null;
                    var unchanged = atVersion is not null && JsonValues.Same(baseline, theirs);
                    var matchesExpect = patch.Expect is not null && patch.Expect.ContainsKey(key) && JsonValues.Same(expect, theirs);
                    if (unchanged || matchesExpect || JsonValues.Same(mine, theirs)) continue;
                    conflicts.Add(new RowConflict { Key = key, Base = expect, Mine = JsonValues.IsEmpty(mine) ? null : mine, Theirs = theirs });
                }
                if (conflicts.Count > 0)
                {
                    ctx.Response.Headers.ETag = FakeHttp.ETag(row.Version);
                    throw new FakeHttpException(409, "version_conflict", "Someone else changed this row.",
                        new RowVersionConflict { Conflicts = conflicts, CurrentVersion = row.Version, Current = ListsStore.ToModel(list, row) });
                }
            }

            var before = new Dictionary<string, JsonElement>();
            var after = new Dictionary<string, JsonElement>();
            foreach (var (key, value) in patch.Changes)
            {
                var old = row.Data.TryGetValue(key, out var o) ? o : JsonValues.Null;
                if (JsonValues.Same(old, value)) continue;
                before[key] = old;
                after[key] = value;
                if (JsonValues.IsEmpty(value)) row.Data.Remove(key); else row.Data[key] = value;
            }
            if (after.Count > 0)
            {
                row.Version++;
                row.UpdatedBy = u.Id;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                list.UpdatedAt = row.UpdatedAt;
                store.Record(row, u, "update", before, after);
                if (list.Source == "github") GitHubEndpoints.UpdateIssueFromRow(store, list, row);
                host.Realtime.Publish("list/" + list.Id, "row.updated", new { row_id = row.Id, version = row.Version, changed_keys = after.Keys.ToList() });
            }
            return FakeHttp.Json(ListsStore.ToModel(list, row), 200, FakeHttp.ETag(row.Version));
        });

        app.MapDelete("/v1/lists/{id}/rows/{rowId}", (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var row = Row(list, rowId);
            FakeHttp.CheckIfMatch(ctx, row.Version, conflictDetails: new { current_version = row.Version, current = ListsStore.ToModel(list, row) });
            row.Deleted = true;
            row.Version++;
            row.UpdatedBy = u.Id;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            store.Record(row, u, "delete", null, null);
            if (list.Source == "github") GitHubEndpoints.SetIssueState(store, list, row, "closed");
            host.Realtime.Publish("list/" + list.Id, "row.deleted", new { row_id = row.Id, version = row.Version });
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/lists/{id}/rows/{rowId}/restore", (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var row = list.Rows.FirstOrDefault(r => r.Id == rowId) ?? throw FakeHttp.NotFound("That row doesn't exist.");
            if (row.Deleted)
            {
                row.Deleted = false;
                row.Version++;
                row.UpdatedBy = u.Id;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                store.Record(row, u, "restore", null, null);
                if (list.Source == "github") GitHubEndpoints.SetIssueState(store, list, row, "open");
                host.Realtime.Publish("list/" + list.Id, "row.created", new { row_id = row.Id, version = row.Version });
            }
            return FakeHttp.Json(ListsStore.ToModel(list, row), 200, FakeHttp.ETag(row.Version));
        });

        app.MapPut("/v1/lists/{id}/rows/{rowId}/position", async (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var row = Row(list, rowId);
            FakeHttp.CheckIfMatch(ctx, row.Version, conflictDetails: new { current_version = row.Version, current = ListsStore.ToModel(list, row) });
            var body = await FakeHttp.BodyAsync(ctx);
            var ordered = list.LiveRows.Where(r => r.Id != row.Id).OrderBy(r => r.Position, StringComparer.Ordinal).ToList();
            string? lo, hi;
            if (body.Str("after_id") is { } afterId)
            {
                var i = ordered.FindIndex(r => r.Id == afterId);
                if (i < 0) throw FakeHttp.Validation("after_id", "not_found");
                lo = ordered[i].Position;
                hi = i + 1 < ordered.Count ? ordered[i + 1].Position : null;
            }
            else if (body.Str("before_id") is { } beforeId)
            {
                var i = ordered.FindIndex(r => r.Id == beforeId);
                if (i < 0) throw FakeHttp.Validation("before_id", "not_found");
                hi = ordered[i].Position;
                lo = i > 0 ? ordered[i - 1].Position : null;
            }
            else throw FakeHttp.Validation("after_id", "Send after_id or before_id.");
            row.Position = FractionalIndex.Between(lo, hi);
            row.Version++;
            row.UpdatedBy = u.Id;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            store.Record(row, u, "move", null, null);
            host.Realtime.Publish("list/" + list.Id, "row.moved", new { row_id = row.Id, version = row.Version });
            return FakeHttp.Json(ListsStore.ToModel(list, row), 200, FakeHttp.ETag(row.Version));
        });

        app.MapGet("/v1/lists/{id}/rows/{rowId}/history", (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var row = list.Rows.FirstOrDefault(r => r.Id == rowId) ?? throw FakeHttp.NotFound("That row doesn't exist.");
            return FakeHttp.Page(ctx, row.History.ToList());
        });

        app.MapPost("/v1/lists/{id}/rows/{rowId}/history/{version}/restore", (HttpContext ctx, string id, string rowId, long version) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var row = Row(list, rowId);
            var entry = row.History.FirstOrDefault(h => h.Version == version) ?? throw FakeHttp.NotFound("That version doesn't exist.");
            var snapshot = entry.Diff.Snapshot ?? throw FakeHttp.Validation("version", "That version has no snapshot.");
            var before = new Dictionary<string, JsonElement>(row.Data);
            row.Data = snapshot.Where(kv => list.Fields.Any(f => f.Key == kv.Key && f.ArchivedAt is null)).ToDictionary(kv => kv.Key, kv => kv.Value);
            row.Version++;
            row.UpdatedBy = u.Id;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            store.Record(row, u, "restore", before, new Dictionary<string, JsonElement>(row.Data));
            host.Realtime.Publish("list/" + list.Id, "row.updated", new { row_id = row.Id, version = row.Version, changed_keys = before.Keys.Union(row.Data.Keys).ToList() });
            return FakeHttp.Json(ListsStore.ToModel(list, row), 200, FakeHttp.ETag(row.Version));
        });

        // ── Comments ──

        app.MapGet("/v1/lists/{id}/rows/{rowId}/comments", (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            return FakeHttp.DataList(Row(list, rowId).Comments.ToList());
        });

        app.MapPost("/v1/lists/{id}/rows/{rowId}/comments", async (HttpContext ctx, string id, string rowId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "commenter");
            var row = Row(list, rowId);
            var body = await FakeHttp.BodyAsync(ctx);
            var text = body.Str("body")?.Trim() ?? "";
            if (text.Length is 0 or > 5000) throw FakeHttp.Validation("body", "Write 1 to 5,000 characters.");
            var parent = body.Str("parent_id");
            if (parent is not null && row.Comments.All(c => c.Id != parent)) throw FakeHttp.Validation("parent_id", "not_found");
            var comment = new RowComment
            {
                Id = FakeIds.New("rc_"),
                ParentId = parent,
                Body = text,
                Author = new RowCommentAuthor { Id = u.Id, Handle = u.Handle, DisplayName = u.DisplayName },
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            row.Comments.Add(comment);
            // @mentions notify the people mentioned (when they can see the list).
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(?<![\w@])@([A-Za-z0-9_]{1,30})"))
                if (state.UserByHandle(m.Groups[1].Value) is { } mentioned && mentioned.Id != u.Id && store.RoleOf(list, mentioned) is not null)
                    host.Realtime.PublishToUser(mentioned, "notification.created", new { category = "list_mention", list_id = list.Id, row_id = row.Id });
            return FakeHttp.Json(comment, 201);
        });

        app.MapPatch("/v1/lists/{id}/rows/{rowId}/comments/{commentId}", async (HttpContext ctx, string id, string rowId, string commentId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "commenter");
            var comment = Row(list, rowId).Comments.FirstOrDefault(c => c.Id == commentId) ?? throw FakeHttp.NotFound("That comment doesn't exist.");
            if (comment.Author.Id != u.Id) throw new FakeHttpException(403, "forbidden", "You can only edit your own comments.");
            var text = (await FakeHttp.BodyAsync(ctx)).Str("body")?.Trim() ?? "";
            if (text.Length is 0 or > 5000) throw FakeHttp.Validation("body", "Write 1 to 5,000 characters.");
            comment.Body = text;
            comment.EditedAt = DateTimeOffset.UtcNow.ToString("O");
            return FakeHttp.Json(comment);
        });

        app.MapDelete("/v1/lists/{id}/rows/{rowId}/comments/{commentId}", (HttpContext ctx, string id, string rowId, string commentId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "commenter");
            var row = Row(list, rowId);
            var comment = row.Comments.FirstOrDefault(c => c.Id == commentId) ?? throw FakeHttp.NotFound("That comment doesn't exist.");
            if (comment.Author.Id != u.Id && ListsStore.Rank(store.RoleOf(list, u)) < ListsStore.Rank("manager"))
                throw new FakeHttpException(403, "forbidden", "You can only delete your own comments.");
            row.Comments.Remove(comment);
            return FakeHttp.NoContent();
        });
    }

    private static FakeRow Row(FakeList list, string rowId) =>
        list.Rows.FirstOrDefault(r => r.Id == rowId && !r.Deleted) ?? throw FakeHttp.NotFound("That row doesn't exist.");

    private static Dictionary<string, JsonElement> Merged(Dictionary<string, JsonElement> data, Dictionary<string, JsonElement> changes)
    {
        var merged = new Dictionary<string, JsonElement>(data);
        foreach (var (k, v) in changes)
            if (JsonValues.IsEmpty(v)) merged.Remove(k); else merged[k] = v;
        // Keep explicit clears visible to the validator (required fields).
        foreach (var (k, v) in changes) if (JsonValues.IsEmpty(v)) merged[k] = JsonValues.Null;
        return merged;
    }

    private static long? IfMatchVersion(HttpContext ctx)
    {
        var header = ctx.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrEmpty(header) || header == "*") return null;
        var v = header.StartsWith("W/", StringComparison.Ordinal) ? header[2..] : header;
        return long.TryParse(v.Trim('"'), out var version)
            ? version
            : throw new FakeHttpException(400, "invalid_if_match", "If-Match isn't a valid version.");
    }
}
