using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>Lists themselves: CRUD, duplicate, transfer, templates from lists, export/import, sync, graph, watch.</summary>
internal static class ListsCrudEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        var state = host.State;

        app.MapGet("/v1/lists", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var scope = ctx.Request.Query["scope"].ToString() is { Length: > 0 } s ? s : "mine";
            if (scope is not ("mine" or "shared" or "watching" or "all" or "trash")) throw FakeHttp.Validation("scope", "Unknown scope.");
            var folder = ctx.Request.Query["folder_id"].ToString();
            var q = ctx.Request.Query["q"].ToString();
            List<FakeList> lists;
            lock (store.Gate) lists = store.Lists.Values.ToList();
            var result = lists.Where(l => scope switch
            {
                "mine" => l.OwnerId == u.Id && l.DeletedAt is null,
                "shared" => l.OwnerId != u.Id && l.Grants.ContainsKey(u.Id) && l.DeletedAt is null,
                "watching" => l.Watchers.ContainsKey(u.Id) && l.DeletedAt is null,
                "all" => (l.OwnerId == u.Id || l.Grants.ContainsKey(u.Id)) && l.DeletedAt is null,
                _ => l.OwnerId == u.Id && l.DeletedAt is not null,
            })
            .Where(l => string.IsNullOrEmpty(folder) || l.FolderId == folder)
            .Where(l => string.IsNullOrEmpty(q) || l.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (l.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(l => l.UpdatedAt).ThenBy(l => l.Id, StringComparer.Ordinal)
            .Select(l =>
            {
                var model = store.ToModel(l, u);
                // A public list the caller only watches has no role.
                if (scope == "watching" && l.OwnerId != u.Id && !l.Grants.ContainsKey(u.Id)) model.MyRole = null;
                return model;
            })
            .ToList();
            return FakeHttp.Page(ctx, result);
        });

        app.MapPost("/v1/lists", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var list = CreateFromBody(u, body, store, host);
            return FakeHttp.Json(store.ToModel(list, u, "fields,views"), 201, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapGet("/v1/lists/graph", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            List<FakeList> lists;
            lock (store.Gate) lists = store.Lists.Values.Where(l => l.DeletedAt is null && (l.OwnerId == u.Id || l.Grants.ContainsKey(u.Id))).ToList();
            var ids = lists.Select(l => l.Id).ToHashSet();
            var edges = new List<ListGraphEdgesItem>();
            foreach (var c in store.Connections.Where(c => ids.Contains(c.FromListId) && ids.Contains(c.ToListId)))
                edges.Add(new ListGraphEdgesItem { Id = c.Id, Kind = "connection", From = c.FromListId, To = c.ToListId, Label = c.Label });
            foreach (var l in lists.Where(l => l.ParentListId is not null && ids.Contains(l.ParentListId)))
                edges.Add(new ListGraphEdgesItem { Id = "parent:" + l.Id, Kind = "parent", From = l.ParentListId!, To = l.Id });
            foreach (var l in lists)
                foreach (var f in ListsStore.ActiveFields(l).Where(f => f.Type == FieldTypes.ListRef && f.Validation?.ListId is { } t && ids.Contains(t)))
                    edges.Add(new ListGraphEdgesItem { Id = $"ref:{l.Id}:{f.Key}", Kind = "ref", From = l.Id, To = f.Validation!.ListId!, Label = f.Key });
            return FakeHttp.Json(new ListGraph
            {
                Nodes = lists.Select(l => new ListGraphNodesItem
                {
                    Id = l.Id, Title = l.Title, ParentListId = l.ParentListId, FolderId = l.OwnerId == u.Id ? l.FolderId : null,
                    RowCount = l.LiveRows.Count(), Visibility = l.Visibility, Source = l.Source, MyRole = store.RoleOf(l, u),
                    Fields = ListsStore.ActiveFields(l).Select(f => new ListGraphNodesItemFieldsItem { Key = f.Key, Label = f.Label, Type = f.Type }).ToList(),
                }).ToList(),
                Edges = edges,
            });
        });

        app.MapGet("/v1/lists/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var expand = ctx.Request.Query["expand"].ToString() is { Length: > 0 } e ? e : "fields";
            return FakeHttp.Json(store.ToModel(list, u, expand), 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapGet("/v1/users/{handle}/lists/{slug}", (HttpContext ctx, string handle, string slug) =>
        {
            var u = ctx.User(host);
            FakeList? list;
            lock (store.Gate)
                list = store.Lists.Values.FirstOrDefault(l => l.DeletedAt is null && l.Slug == slug &&
                    string.Equals(l.OwnerHandle, handle.TrimStart('@'), StringComparison.OrdinalIgnoreCase));
            if (list is null || store.RoleOf(list, u) is null) throw FakeHttp.NotFound("That list doesn't exist.");
            return FakeHttp.Json(store.ToModel(list, u, "fields"), 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapPatch("/v1/lists/{id}", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "manager");
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Has("title"))
            {
                var title = body.Str("title")?.Trim() ?? "";
                if (title.Length is 0 or > 200) throw FakeHttp.Validation("title", "Use 1 to 200 characters.");
                list.Title = title;
            }
            if (body.Has("description")) list.Description = body.Str("description");
            if (body.Has("visibility"))
            {
                var v = body.Str("visibility");
                if (v is not ("private" or "link" or "public" or "org")) throw FakeHttp.Validation("visibility", "Unknown visibility.");
                if (v == "org") throw new FakeHttpException(422, "not_available", "Organizations aren't available.");
                list.Visibility = v;
            }
            if (body.Has("folder_id"))
            {
                var folder = body.Str("folder_id");
                if (folder is not null && !(store.Folders.TryGetValue(folder, out var f) && f.Folder.OwnerId == u.Id))
                    throw FakeHttp.Validation("folder_id", "Choose one of your folders.");
                list.FolderId = folder;
            }
            if (body.Has("parent_list_id"))
            {
                var parent = body.Str("parent_list_id");
                if (parent is not null)
                {
                    if (parent == list.Id || IsDescendant(store, parent, list.Id)) throw FakeHttp.Validation("parent_list_id", "A list can't be its own ancestor.");
                    store.Get(parent, u, "editor");
                }
                list.ParentListId = parent;
            }
            if (body.Bool("collaborative") is { } c) list.Collaborative = c;
            if (body.Bool("searchable_rows") is { } sr) list.SearchableRows = sr;
            list.UpdatedAt = DateTimeOffset.UtcNow;
            return FakeHttp.Json(store.ToModel(list, u, "fields"), 200, FakeHttp.ETag(list.SchemaVersion));
        });

        app.MapDelete("/v1/lists/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "owner");
            list.DeletedAt = DateTimeOffset.UtcNow;
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/lists/{id}/restore", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "owner", allowDeleted: true);
            if (list.DeletedAt is not null) store.CheckListLimit(u);
            list.DeletedAt = null;
            list.UpdatedAt = DateTimeOffset.UtcNow;
            return FakeHttp.Json(store.ToModel(list, u, "fields"));
        });

        app.MapPost("/v1/lists/{id}/duplicate", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var source = store.Get(id, u);
            var body = await FakeHttp.BodyAsync(ctx);
            store.CheckListLimit(u);
            var copy = store.NewList(u, body.Str("title") is { Length: > 0 } t ? t : source.Title + " (copy)");
            copy.Description = source.Description;
            copy.Fields.AddRange(source.Fields.Where(f => f.ArchivedAt is null).Select(ListsStore.Clone));
            copy.CreatedFrom = new() { ["duplicate_of"] = JsonValues.From(source.Id) };
            if (body.Bool("include_rows") == true)
                foreach (var r in source.LiveRows.OrderBy(r => r.Position, StringComparer.Ordinal))
                    store.AddRow(copy, u, new Dictionary<string, JsonElement>(r.Data));
            return FakeHttp.Json(store.ToModel(copy, u, "fields,views"), 201, FakeHttp.ETag(copy.SchemaVersion));
        });

        app.MapPost("/v1/lists/{id}/transfer", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "owner");
            var body = await FakeHttp.BodyAsync(ctx);
            var to = (body.Str("to_user_id") ?? body.Str("handle")) is { } who ? state.UserById(who) : null;
            if (to is null) throw FakeHttp.Validation("handle", "There's no one with that handle.");
            if (to.Id == u.Id) throw FakeHttp.Validation("handle", "You already own this list.");
            list.OwnerId = to.Id;
            list.OwnerHandle = to.Handle ?? "";
            list.FolderId = null;
            list.Grants.Remove(to.Id);
            list.Grants[u.Id] = "manager";
            list.UpdatedAt = DateTimeOffset.UtcNow;
            return FakeHttp.Json(store.ToModel(list, u, "fields"));
        });

        app.MapPost("/v1/lists/{id}/save-as-template", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var body = await FakeHttp.BodyAsync(ctx);
            var name = body.Str("name")?.Trim();
            if (string.IsNullOrEmpty(name)) throw FakeHttp.Validation("name", "Give the template a name.");
            var template = new ListTemplate
            {
                Id = FakeIds.New("lt_"),
                Scope = "mine",
                OwnerId = u.Id,
                Name = name,
                Description = list.Description,
                Fields = ListsStore.ActiveFields(list).Select(ToTemplateField).ToList(),
                SampleRows = body.Bool("include_rows") == true
                    ? list.LiveRows.OrderBy(r => r.Position, StringComparer.Ordinal).Take(10).Select(r => new Dictionary<string, JsonElement>(r.Data)).ToList()
                    : [],
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            lock (store.Gate) store.Templates.Add(template);
            return FakeHttp.Json(template, 201);
        });

        app.MapGet("/v1/lists/{id}/contributors", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var entries = list.Rows.SelectMany(r => r.History).Where(h => h.Actor is not null).ToList();
            var data = entries.GroupBy(h => h.Actor!.Id).Select(g =>
            {
                var who = state.UserById(g.Key);
                return new ListContributor
                {
                    Id = g.Key,
                    Handle = who?.Handle,
                    DisplayName = who?.DisplayName,
                    Edits = g.Count(),
                    Added = g.Count(h => h.Op == "create"),
                    Edited = g.Count(h => h.Op != "create"),
                    LastContributedAt = g.Max(h => h.CreatedAt),
                };
            }).OrderByDescending(c => c.Edits).ToList();
            return FakeHttp.Json(new { data, total = data.Count });
        });

        app.MapPut("/v1/lists/{id}/watch", async (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var mode = body.ValueKind == JsonValueKind.Object ? body.Str("mode") ?? "immediate" : "immediate";
            if (mode is not ("digest" or "immediate")) throw FakeHttp.Validation("mode", "Use digest or immediate.");
            list.Watchers[u.Id] = mode;
            return FakeHttp.Json(new WatchState { Watching = true, Mode = mode });
        });

        app.MapDelete("/v1/lists/{id}/watch", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            list.Watchers.Remove(u.Id);
            return FakeHttp.NoContent();
        });

        app.MapGet("/v1/lists/{id}/rss", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            if (list.Visibility != "public") throw FakeHttp.NotFound("Only public lists have a feed.");
            var items = string.Concat(list.LiveRows.Select(r => $"<item><guid>{r.Id}</guid></item>"));
            return Results.Text($"<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>{list.Title}</title>{items}</channel></rss>", "application/rss+xml");
        });

        app.MapGet("/v1/lists/{id}/export", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var list = store.Get(id, u);
            var format = ctx.Request.Query["format"].ToString() is { Length: > 0 } f ? f : "csv";
            if (format is not ("csv" or "json" or "md")) throw FakeHttp.Validation("format", "Use csv, json or md.");
            if (list.LiveRows.Count() > store.InlineExportLimit)
            {
                var job = state.AddJob(u, "export", ["list_rows"], format, "mine", host);
                return FakeHttp.Json(new { export_id = job.Id, status = job.Status }, 202);
            }
            var fields = ListsStore.ActiveFields(list);
            var rows = list.LiveRows.OrderBy(r => r.Position, StringComparer.Ordinal).ToList();
            return format switch
            {
                "json" => Results.Text(JsonSerializer.Serialize(rows.Select(r => r.Data), IlJson.Options), "application/json"),
                "md" => Results.Text(Markdown(list, fields, rows), "text/markdown"),
                _ => Results.Text(Csv(fields, rows), "text/csv"),
            };
        });

        app.MapPost("/v1/lists/{id}/import", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            var body = await FakeHttp.BodyAsync(ctx);
            var mediaId = body.Str("media_id") ?? "";
            if (!store.Uploads.TryGetValue(mediaId, out var bytes)) throw FakeHttp.Validation("media_id", "not_found");
            var mapping = body.TryGetProperty("mapping", out var m) && m.ValueKind == JsonValueKind.Object
                ? m.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!)
                : null;
            var rows = CsvRows(list, Encoding.UTF8.GetString(bytes), mapping, out var errors);
            if (errors.Count > 0)
                throw new FakeHttpException(422, "validation_failed", $"{errors.Count} rows can't be imported; nothing was added.", new { rows = errors });
            var created = rows.Select(r => store.AddRow(list, u, r)).ToList();
            if (created.Count > 0)
                host.Realtime.Publish("list/" + list.Id, "row.created", new { row_ids = created.Select(r => r.Id).ToList(), count = created.Count });
            var job = state.AddJob(u, "import", ["list_csv"], "csv", "mine", host);
            job.Stats = new() { ["created"] = JsonValues.From(created.Count), ["skipped"] = JsonValues.From(0), ["failed"] = JsonValues.From(0), ["list_id"] = JsonValues.From(list.Id) };
            return FakeHttp.Json(new { import_id = job.Id, status = "queued" }, 202);
        });

        app.MapPost("/v1/lists/{id}/sync", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var list = store.Get(id, u, "editor");
            if (list.Source != "github") throw new FakeHttpException(400, "unsupported_for_source", "Only GitHub-backed lists sync.");
            var failure = store.NextSyncFailure;
            store.NextSyncFailure = null;
            _ = Task.Run(async () =>
            {
                await Task.Delay(60);
                if (failure is not null)
                {
                    host.Realtime.Publish("list/" + list.Id, "list.sync_failed", new { list_id = list.Id, reason = failure });
                    return;
                }
                var (created, updated, deleted) = GitHubEndpoints.SyncFromRepo(store, list, u);
                host.Realtime.Publish("list/" + list.Id, "list.synced", new { list_id = list.Id, rows = list.LiveRows.Count(), created, updated, deleted });
            });
            return FakeHttp.Json(new { status = "queued" }, 202);
        });
    }

    private static bool IsDescendant(ListsStore store, string candidate, string ancestor)
    {
        var seen = new HashSet<string>();
        var current = candidate;
        while (current is not null && seen.Add(current) && store.Lists.TryGetValue(current, out var l))
        {
            if (l.ParentListId == ancestor) return true;
            current = l.ParentListId;
        }
        return false;
    }

    public static TemplateField ToTemplateField(Field f) => IlJson.Deserialize<TemplateField>(IlJson.Serialize(f))!;

    public static Field FromTemplateField(TemplateField f) => IlJson.Deserialize<Field>(IlJson.Serialize(f))!;

    /// <summary>Validates field definitions from a request (keys, labels, types, options, rules).</summary>
    public static List<Field> ReadFields(JsonElement body, string property = "fields")
    {
        if (!body.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        List<Field> fields;
        try { fields = arr.Deserialize<List<Field>>(IlJson.Options) ?? []; }
        catch (JsonException) { throw FakeHttp.Validation(property, "Fields aren't valid."); }
        if (fields.Count > FieldKeys.MaxFields) throw FakeHttp.Validation(property, "At most 200 fields.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            CheckField(f, $"{property}.{i}");
            if (!keys.Add(f.Key)) throw FakeHttp.Validation($"{property}.{i}.key", "duplicate");
        }
        foreach (var f in fields.Where(f => f.Visibility is not null))
            CheckRule(f, keys);
        return fields;
    }

    public static void CheckField(Field f, string path)
    {
        if (!FieldKeys.IsValid(f.Key)) throw FakeHttp.Validation(path + ".key", "invalid");
        if (string.IsNullOrWhiteSpace(f.Label) || f.Label.Length > FieldKeys.MaxLabelLength) throw FakeHttp.Validation(path + ".label", "Use 1 to 120 characters.");
        if (!FieldTypes.All.Contains(f.Type)) throw FakeHttp.Validation(path + ".type", "Unknown type.");
        if (f.Options is { Count: > 0 } options)
        {
            if (options.Any(o => string.IsNullOrEmpty(o.Value) || string.IsNullOrEmpty(o.Label))) throw FakeHttp.Validation(path + ".options", "Options need a value and a label.");
            if (options.Select(o => o.Value).Distinct().Count() != options.Count) throw FakeHttp.Validation(path + ".options", "Option values must be unique.");
        }
        if (f.DefaultDynamic is { } dyn && !FieldTypes.DynamicDefaultsFor(f.Type).Contains(dyn))
            throw FakeHttp.Validation(path + ".default_dynamic", "Not available for this type.");
        if (f.Validation?.Currency is { } cur && (cur.Length != 3 || !cur.All(char.IsUpper))) throw FakeHttp.Validation(path + ".validation.currency", "Use an ISO 4217 code.");
        if (!JsonValues.IsEmpty(f.DefaultValue) && FieldValues.Validate(f, f.DefaultValue) is { } err) throw FakeHttp.Validation(path + ".default_value", err);
    }

    public static void CheckRule(Field f, IEnumerable<string> keys)
    {
        try
        {
            var node = RuleGroups.FromModel(f.Visibility);
            if (node is not null) RuleGroups.Validate(node, keys, "visibility");
        }
        catch (RuleGroupFormatException e)
        {
            throw new FakeHttpException(422, "validation_failed", e.Message, new { fields = new Dictionary<string, string> { [e.Field] = e.Code } });
        }
    }

    /// <summary>POST /v1/lists: fields, template, GitHub source or initial rows.</summary>
    public static FakeList CreateFromBody(FakeUser u, JsonElement body, ListsStore store, FakeServerHost host)
    {
        var title = body.Str("title")?.Trim() ?? "";
        if (title.Length is 0 or > 200) throw FakeHttp.Validation("title", "Use 1 to 200 characters.");
        var visibility = body.Str("visibility") ?? "private";
        if (visibility is not ("private" or "link" or "public" or "org")) throw FakeHttp.Validation("visibility", "Unknown visibility.");
        if (visibility == "org") throw new FakeHttpException(422, "not_available", "Organizations aren't available.");
        var folderId = body.Str("folder_id");
        if (folderId is not null && !(store.Folders.TryGetValue(folderId, out var folder) && folder.Folder.OwnerId == u.Id))
            throw FakeHttp.Validation("folder_id", "Choose one of your folders.");
        var parentId = body.Str("parent_list_id");
        if (parentId is not null) store.Get(parentId, u, "editor");

        var fields = ReadFields(body);
        List<Dictionary<string, JsonElement>>? sampleRows = null;
        Dictionary<string, JsonElement>? createdFrom = null;
        var templateId = body.Str("template_id");
        string? repo = null;
        if (body.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
        {
            if (fields.Count > 0 || templateId is not null || body.Has("initial_rows"))
                throw FakeHttp.Validation("source", "not_allowed_for_source");
            repo = $"{source.Str("owner")}/{source.Str("repo")}";
            if (store.GitHubDisconnected.Contains(u.Id)) throw new FakeHttpException(409, "account_not_configured", "Connect GitHub in Settings → Integrations first.");
            if (!store.Repos.ContainsKey(repo)) throw FakeHttp.Validation("source.repo", "There's no such repository.");
            fields = GitHubEndpoints.IssueFields();
        }
        else if (templateId is not null)
        {
            var template = store.Templates.FirstOrDefault(t => t.Id == templateId && (t.Scope != "mine" || t.OwnerId == u.Id))
                           ?? throw FakeHttp.Validation("template_id", "not_found");
            fields = template.Fields.Select(FromTemplateField).ToList();
            sampleRows = template.SampleRows;
            createdFrom = new() { ["template_id"] = JsonValues.From(template.Id) };
        }

        List<Dictionary<string, JsonElement>>? initialRows = null;
        if (body.TryGetProperty("initial_rows", out var ir) && ir.ValueKind == JsonValueKind.Array)
            initialRows = ir.Deserialize<List<Dictionary<string, JsonElement>>>(IlJson.Options);
        initialRows ??= sampleRows;

        store.CheckListLimit(u);
        for (var i = 0; i < fields.Count; i++) if (fields[i].DisplayOrder == 0 && i > 0) fields[i].DisplayOrder = i;

        var list = store.NewList(u, title);
        list.Description = body.Str("description");
        list.Visibility = visibility;
        list.FolderId = folderId;
        list.ParentListId = parentId;
        list.CreatedFrom = createdFrom;
        list.Fields.AddRange(fields);
        if (repo is not null)
        {
            list.Source = "github";
            list.GitHubRepo = repo;
            GitHubEndpoints.SyncFromRepo(store, list, u);
        }
        if (initialRows is { Count: > 0 })
        {
            var errors = ValidateRows(list, initialRows.Cast<IReadOnlyDictionary<string, JsonElement>>().ToList());
            if (errors.Count > 0)
            {
                lock (store.Gate) store.Lists.Remove(list.Id);
                throw new FakeHttpException(422, errors.Any(e => e.Fields.ContainsValue("undeclared_key")) ? "undeclared_key" : "validation_failed",
                    "Some rows aren't valid; nothing was created.", new { rows = errors.Select(e => new { index = e.Index, code = e.Code, fields = e.Fields }) });
            }
            foreach (var r in initialRows)
            {
                var data = new Dictionary<string, JsonElement>(r);
                ListsStore.ApplyDefaults(list, u, data);
                store.AddRow(list, u, data);
            }
        }
        return list;
    }

    public static List<(int Index, string Code, Dictionary<string, string> Fields)> ValidateRows(FakeList list, IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> rows)
    {
        var errors = new List<(int Index, string Code, Dictionary<string, string> Fields)>();
        for (var i = 0; i < rows.Count; i++)
        {
            var e = ListsStore.RowErrors(list, rows[i]);
            if (e.Count > 0) errors.Add((i, e.ContainsValue("undeclared_key") ? "undeclared_key" : "validation_failed", e));
        }
        return errors;
    }

    /// <summary>Parses CSV text into rows for a list, mapping columns by <paramref name="mapping"/> or by key/label.</summary>
    public static List<Dictionary<string, JsonElement>> CsvRows(FakeList list, string text, IReadOnlyDictionary<string, string>? mapping, out List<object> errors)
    {
        errors = new List<object>();
        var table = DelimitedText.ParseCsv(text);
        var rows = new List<Dictionary<string, JsonElement>>();
        if (table.Count == 0) return rows;
        var fields = ListsStore.ActiveFields(list);
        var header = table[0];
        var columns = header.Select(h =>
        {
            if (mapping is not null) return mapping.TryGetValue(h, out var k) && k.Length > 0 ? fields.FirstOrDefault(f => f.Key == k) : null;
            return fields.FirstOrDefault(f => f.Key == h) ?? fields.FirstOrDefault(f => string.Equals(f.Label, h, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        for (var i = 1; i < table.Count; i++)
        {
            var data = new Dictionary<string, JsonElement>();
            var rowErrors = new Dictionary<string, string>();
            for (var c = 0; c < columns.Count && c < table[i].Count; c++)
            {
                if (columns[c] is not { } field) continue;
                var parsed = FieldValues.Parse(field, table[i][c]);
                if (!parsed.Ok) rowErrors[field.Key] = parsed.Error!;
                else if (parsed.Value is { } v) data[field.Key] = v;
            }
            foreach (var (k, e) in ListsStore.RowErrors(list, data)) rowErrors.TryAdd(k, e);
            if (rowErrors.Count > 0) errors.Add(new { index = i - 1, code = "validation_failed", fields = rowErrors });
            rows.Add(data);
        }
        return rows;
    }

    private static string Csv(List<Field> fields, List<FakeRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", fields.Select(f => Quote(f.Label))));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", fields.Select(f => Quote(FieldValues.Format(f, r.Data.TryGetValue(f.Key, out var v) ? v : null)))));
        return sb.ToString();

        static string Quote(string s) => s.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static string Markdown(FakeList list, List<Field> fields, List<FakeRow> rows)
    {
        var sb = new StringBuilder($"# {list.Title}\n\n| {string.Join(" | ", fields.Select(f => f.Label))} |\n|{string.Concat(fields.Select(_ => " --- |"))}\n");
        foreach (var r in rows)
            sb.Append("| ").Append(string.Join(" | ", fields.Select(f => FieldValues.Format(f, r.Data.TryGetValue(f.Key, out var v) ? v : null)))).Append(" |\n");
        return sb.ToString();
    }
}
