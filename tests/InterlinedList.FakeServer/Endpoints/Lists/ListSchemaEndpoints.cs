using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>Fields (schema version + If-Match, dry-run type checks, archive/restore, order) and views.</summary>
internal static class ListSchemaEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        // ── Fields ──

        app.MapGet("/v1/lists/{id}/fields", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var includeArchived = ctx.Request.Query["include_archived"] == "true";
            var data = includeArchived
                ? list.Fields.OrderBy(f => f.ArchivedAt is null ? 0 : 1).ThenBy(f => f.DisplayOrder).Select(ListsStore.Clone).ToList()
                : ListsStore.ActiveFields(list);
            return FakeHttp.Json(new FieldList { SchemaVersion = list.SchemaVersion, Data = data }, 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapPost("/v1/lists/{id}/fields", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            Fixed(list);
            FakeHttp.CheckIfMatch(ctx, list.SchemaVersion);
            var body = await FakeHttp.BodyAsync(ctx);
            Field field;
            try { field = body.Deserialize<Field>(IlJson.Options)!; }
            catch (JsonException) { throw FakeHttp.Validation("field", "Not a valid field."); }
            ListsCrudEndpoints.CheckField(field, "field");
            if (list.Fields.Any(f => f.Key == field.Key))
                throw new FakeHttpException(409, "field_exists", $"A field with the key “{field.Key}” exists (archived fields too: restore it instead).");
            if (list.Fields.Count(f => f.ArchivedAt is null) >= FieldKeys.MaxFields) throw FakeHttp.Validation("fields", "A list has at most 200 fields.");
            ListsCrudEndpoints.CheckRule(field, list.Fields.Where(f => f.ArchivedAt is null).Select(f => f.Key).Append(field.Key));
            if (!body.Has("display_order")) field.DisplayOrder = list.Fields.Select(f => f.DisplayOrder).DefaultIfEmpty(-1).Max() + 1;
            field.ArchivedAt = null;
            list.Fields.Add(field);
            Bump(list, host);
            return FakeHttp.Json(field, 201, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapPatch("/v1/lists/{id}/fields/{key}", async (HttpContext ctx, string id, string key) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            Fixed(list);
            FakeHttp.CheckIfMatch(ctx, list.SchemaVersion);
            var field = list.Fields.FirstOrDefault(f => f.Key == key && f.ArchivedAt is null) ?? throw FakeHttp.NotFound("That field doesn't exist.");
            var body = await FakeHttp.BodyAsync(ctx);
            // Merge the changes into a copy.
            var merged = JsonSerializer.SerializeToNode(field, IlJson.Options)!.AsObject();
            foreach (var p in body.EnumerateObject())
            {
                if (p.Name is "key") continue;
                merged[p.Name] = System.Text.Json.Nodes.JsonNode.Parse(p.Value.GetRawText());
            }
            var updated = merged.Deserialize<Field>(IlJson.Options)!;
            ListsCrudEndpoints.CheckField(updated, "field");
            ListsCrudEndpoints.CheckRule(updated, list.Fields.Where(f => f.ArchivedAt is null).Select(f => f.Key));
            var failing = list.LiveRows
                .Where(r => r.Data.TryGetValue(key, out var v) && FieldValues.Validate(updated, v) is not null)
                .Select(r => r.Id).ToList();
            var dryRun = ctx.Request.Query["dry_run"] == "true";
            if (!dryRun)
            {
                list.Fields[list.Fields.IndexOf(field)] = updated;
                Bump(list, host);
            }
            return FakeHttp.Json(new FieldTypeCheckResult
            {
                DryRun = dryRun ? true : null,
                Field = updated,
                FailingRows = failing.Take(500).ToList(),
                FailingCount = failing.Count,
            }, 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapDelete("/v1/lists/{id}/fields/{key}", (HttpContext ctx, string id, string key) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            Fixed(list);
            FakeHttp.CheckIfMatch(ctx, list.SchemaVersion);
            var field = list.Fields.FirstOrDefault(f => f.Key == key && f.ArchivedAt is null) ?? throw FakeHttp.NotFound("That field doesn't exist.");
            field.ArchivedAt = DateTimeOffset.UtcNow.ToString("O");
            Bump(list, host);
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/lists/{id}/fields/{key}/restore", (HttpContext ctx, string id, string key) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            Fixed(list);
            FakeHttp.CheckIfMatch(ctx, list.SchemaVersion);
            var field = list.Fields.FirstOrDefault(f => f.Key == key && f.ArchivedAt is not null) ?? throw FakeHttp.NotFound("That field isn't archived.");
            field.ArchivedAt = null;
            field.DisplayOrder = list.Fields.Max(f => f.DisplayOrder) + 1;
            Bump(list, host);
            return FakeHttp.Json(field, 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapPut("/v1/lists/{id}/fields:order", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            Fixed(list);
            FakeHttp.CheckIfMatch(ctx, list.SchemaVersion);
            var keys = (await FakeHttp.BodyAsync(ctx)).StrList("keys");
            var active = list.Fields.Where(f => f.ArchivedAt is null).ToList();
            if (keys.Count != active.Count || keys.Distinct().Count() != keys.Count || keys.Any(k => active.All(f => f.Key != k)))
                throw FakeHttp.Validation("keys", "Send every active field key once.");
            for (var i = 0; i < keys.Count; i++) active.First(f => f.Key == keys[i]).DisplayOrder = i;
            Bump(list, host);
            return FakeHttp.Json(new { data = ListsStore.ActiveFields(list) }, 200, FakeHttp.ETag(list.SchemaVersion));
        });

        // ── Views ──

        app.MapGet("/v1/lists/{id}/views", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var prefs = list.Prefs.TryGetValue(u.Id, out var p) ? p : new ViewPrefs();
            return FakeHttp.Json(new { data = ListsStore.VisibleViews(list, u), prefs });
        });

        app.MapPost("/v1/lists/{id}/views", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u);
            var body = await FakeHttp.BodyAsync(ctx);
            var name = body.Str("name")?.Trim();
            if (string.IsNullOrEmpty(name)) throw FakeHttp.Validation("name", "Give the view a name.");
            var scope = body.Str("scope") ?? "personal";
            if (scope == "shared" && ListsStore.Rank(store.RoleOf(list, u)) < ListsStore.Rank("manager"))
                throw new FakeHttpException(403, "forbidden", "Only managers can create shared views.");
            var kind = body.Str("kind") ?? "table";
            if (kind is not ("table" or "kanban" or "calendar" or "gallery" or "tree")) throw FakeHttp.Validation("kind", "Unknown view kind.");
            var config = ReadConfig(list, body);
            var view = new View
            {
                Id = FakeIds.New("lv_"),
                ListId = list.Id,
                OwnerId = scope == "personal" ? u.Id : null,
                Scope = scope,
                Name = name,
                Kind = kind,
                Config = config,
                Position = list.Views.Count,
            };
            list.Views.Add(view);
            if (scope == "shared" && body.Bool("is_default") == true) SetDefault(list, view);
            if (scope == "shared") host.Realtime.Publish("list/" + list.Id, "view.changed", new { view_id = view.Id });
            return FakeHttp.Json(view, 201);
        });

        app.MapPatch("/v1/lists/{id}/views/{viewId}", async (HttpContext ctx, string id, string viewId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u);
            var view = EditableView(store, list, u, viewId);
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("name") is { Length: > 0 } name) view.Name = name;
            if (body.Str("kind") is { } kind) view.Kind = kind;
            if (body.Has("config")) view.Config = ReadConfig(list, body);
            if (body.Bool("is_default") == true)
            {
                if (view.Scope != "shared") throw FakeHttp.Validation("is_default", "Only shared views can be the default.");
                if (ListsStore.Rank(store.RoleOf(list, u)) < ListsStore.Rank("manager"))
                    throw new FakeHttpException(403, "forbidden", "Only managers can set the default view.");
                SetDefault(list, view);
            }
            if (view.Scope == "shared") host.Realtime.Publish("list/" + list.Id, "view.changed", new { view_id = view.Id });
            return FakeHttp.Json(view);
        });

        app.MapDelete("/v1/lists/{id}/views/{viewId}", (HttpContext ctx, string id, string viewId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u);
            var view = EditableView(store, list, u, viewId);
            list.Views.Remove(view);
            if (view.Scope == "shared") host.Realtime.Publish("list/" + list.Id, "view.changed", new { view_id = view.Id });
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/lists/{id}/views/{viewId}/fork", (HttpContext ctx, string id, string viewId) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u);
            var source = ListsStore.VisibleViews(list, u).FirstOrDefault(v => v.Id == viewId) ?? throw FakeHttp.NotFound("That view doesn't exist.");
            var copy = IlJson.Deserialize<View>(IlJson.Serialize(source))!;
            copy.Id = FakeIds.New("lv_");
            copy.Scope = "personal";
            copy.OwnerId = u.Id;
            copy.IsDefault = false;
            copy.ForkedFrom = source.Id;
            copy.Name = source.Name + " (mine)";
            copy.Position = list.Views.Count;
            list.Views.Add(copy);
            return FakeHttp.Json(copy, 201);
        });

        app.MapPut("/v1/lists/{id}/views/prefs", async (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var body = await FakeHttp.BodyAsync(ctx);
            var prefs = list.Prefs.TryGetValue(u.Id, out var p) ? p : list.Prefs[u.Id] = new ViewPrefs();
            // Null or absent keeps the stored value: a preference can't be cleared.
            foreach (var key in new[] { "last_view_id", "default_view_id" })
            {
                if (body.Str(key) is not { } viewId) continue;
                if (ListsStore.VisibleViews(list, u).All(v => v.Id != viewId)) throw FakeHttp.Validation(key, "not_found");
                if (key == "last_view_id") prefs.LastViewId = viewId; else prefs.DefaultViewId = viewId;
            }
            return FakeHttp.NoContent();
        });
    }

    private static void Fixed(FakeList list)
    {
        if (list.Source == "github") throw new FakeHttpException(400, "unsupported_for_source", "GitHub-backed lists have a fixed schema.");
    }

    private static void Bump(FakeList list, FakeServerHost host)
    {
        list.SchemaVersion++;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        host.Realtime.Publish("list/" + list.Id, "schema.changed", new { schema_version = list.SchemaVersion });
    }

    private static View EditableView(ListsStore store, FakeList list, FakeUser u, string viewId)
    {
        var view = ListsStore.VisibleViews(list, u).FirstOrDefault(v => v.Id == viewId) ?? throw FakeHttp.NotFound("That view doesn't exist.");
        if (view.Scope == "shared" && ListsStore.Rank(store.RoleOf(list, u)) < ListsStore.Rank("manager"))
            throw new FakeHttpException(403, "forbidden", "Only managers can change shared views. Fork it to make your own.");
        return view;
    }

    private static void SetDefault(FakeList list, View view)
    {
        foreach (var v in list.Views) v.IsDefault = false;
        view.IsDefault = true;
    }

    private static ViewConfig ReadConfig(FakeList list, JsonElement body)
    {
        if (!body.TryGetProperty("config", out var c) || c.ValueKind != JsonValueKind.Object) return new ViewConfig();
        ViewConfig config;
        try { config = c.Deserialize<ViewConfig>(IlJson.Options)!; }
        catch (JsonException) { throw FakeHttp.Validation("config", "Not a valid view config."); }
        var keys = ListsStore.ActiveFields(list).Select(f => f.Key).ToHashSet();
        if (config.Filter is not null)
        {
            try
            {
                if (RuleGroups.FromModel(config.Filter) is { } node) RuleGroups.Validate(node, keys, "config.filter");
            }
            catch (RuleGroupFormatException e)
            {
                throw new FakeHttpException(422, "validation_failed", e.Message, new { fields = new Dictionary<string, string> { [e.Field] = e.Code } });
            }
        }
        foreach (var s in config.Sort ?? [])
            if (s.Field is not ("position" or "created_at" or "updated_at") && !keys.Contains(s.Field))
                throw FakeHttp.Validation("config.sort." + s.Field, "unknown_field");
        return config;
    }
}
