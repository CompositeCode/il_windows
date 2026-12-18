using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>Folders, connections and templates.</summary>
internal static class ListOrganizeEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        // ── Folders ──

        app.MapGet("/v1/list-folders", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            List<ListFolder> folders;
            lock (store.Gate)
                folders = store.Folders.Values.Where(f => f.Folder.OwnerId == u.Id).Select(f =>
                {
                    f.Folder.ListCount = store.Lists.Values.Count(l => l.FolderId == f.Folder.Id && l.DeletedAt is null);
                    return f.Folder;
                }).OrderBy(f => f.Position ?? "￿", StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return FakeHttp.DataList(folders);
        });

        app.MapPost("/v1/list-folders", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var name = CheckName(body.Str("name"));
            var parent = body.Str("parent_id");
            if (parent is not null) Folder(store, u, parent);
            CheckUnique(store, u, parent, name, null);
            var folder = new ListFolder
            {
                Id = FakeIds.New("f_"),
                OwnerId = u.Id,
                ParentId = parent,
                Name = name,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            lock (store.Gate) store.Folders[folder.Id] = new FakeFolder { Folder = folder };
            return FakeHttp.Json(folder, 201);
        });

        app.MapPatch("/v1/list-folders/{id}", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var folder = Folder(store, u, id);
            var body = await FakeHttp.BodyAsync(ctx);
            var parent = body.Has("parent_id") ? body.Str("parent_id") : folder.Folder.ParentId;
            if (parent is not null)
            {
                Folder(store, u, parent);
                for (var p = parent; p is not null; p = store.Folders[p].Folder.ParentId)
                    if (p == id) throw FakeHttp.Validation("parent_id", "A folder can't go inside itself.");
            }
            var name = body.Has("name") ? CheckName(body.Str("name")) : folder.Folder.Name;
            CheckUnique(store, u, parent, name, id);
            folder.Folder.Name = name;
            folder.Folder.ParentId = parent;
            if (body.Str("position") is { } pos) folder.Folder.Position = pos;
            folder.Folder.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            return FakeHttp.Json(folder.Folder);
        });

        app.MapDelete("/v1/list-folders/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var folder = Folder(store, u, id);
            var contents = ctx.Request.Query["contents"].ToString() is { Length: > 0 } c ? c : "keep";
            if (contents is not ("keep" or "delete")) throw FakeHttp.Validation("contents", "Use keep or delete.");
            lock (store.Gate)
            {
                if (contents == "keep")
                {
                    foreach (var l in store.Lists.Values.Where(l => l.FolderId == id)) l.FolderId = folder.Folder.ParentId;
                    foreach (var f in store.Folders.Values.Where(f => f.Folder.ParentId == id)) f.Folder.ParentId = folder.Folder.ParentId;
                    store.Folders.Remove(id);
                }
                else
                {
                    DeleteTree(store, id);
                }
            }
            return FakeHttp.NoContent();
        });

        app.MapPut("/v1/list-folders/{id}/watch", async (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var folder = Folder(store, u, id);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var mode = body.ValueKind == JsonValueKind.Object ? body.Str("mode") ?? "immediate" : "immediate";
            folder.Watchers[u.Id] = mode;
            return FakeHttp.Json(new WatchState { Watching = true, Mode = mode });
        });

        app.MapDelete("/v1/list-folders/{id}/watch", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            Folder(store, u, id).Watchers.Remove(u.Id);
            return FakeHttp.NoContent();
        });

        // ── Connections ──

        app.MapGet("/v1/list-connections", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var listId = ctx.Request.Query["list_id"].ToString();
            List<ListConnection> data;
            lock (store.Gate)
                data = store.Connections.Where(c =>
                        (string.IsNullOrEmpty(listId) || c.FromListId == listId || c.ToListId == listId) &&
                        Visible(store, u, c.FromListId) && Visible(store, u, c.ToListId))
                    .ToList();
            return FakeHttp.DataList(data);
        });

        app.MapPost("/v1/list-connections", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var from = store.Get(body.Str("from_list_id") ?? "", u, "editor");
            var to = store.Get(body.Str("to_list_id") ?? "", u);
            if (from.Id == to.Id) throw FakeHttp.Validation("to_list_id", "Connect two different lists.");
            var connection = new ListConnection { Id = FakeIds.New("lc_"), FromListId = from.Id, ToListId = to.Id, Label = body.Str("label") };
            lock (store.Gate) store.Connections.Add(connection);
            return FakeHttp.Json(connection, 201);
        });

        app.MapDelete("/v1/list-connections/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            ListConnection? c;
            lock (store.Gate) c = store.Connections.FirstOrDefault(x => x.Id == id);
            if (c is null) throw FakeHttp.NotFound("That connection doesn't exist.");
            store.Get(c.FromListId, u, "editor");
            lock (store.Gate) store.Connections.Remove(c);
            return FakeHttp.NoContent();
        });

        // ── Templates ──

        app.MapGet("/v1/list-templates", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            List<ListTemplate> data;
            lock (store.Gate) data = store.Templates.Where(t => t.Scope != "mine" || t.OwnerId == u.Id).ToList();
            return FakeHttp.DataList(data);
        });

        app.MapPost("/v1/list-templates", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var name = body.Str("name")?.Trim();
            if (string.IsNullOrEmpty(name)) throw FakeHttp.Validation("name", "Give the template a name.");
            var fields = ListsCrudEndpoints.ReadFields(body);
            var template = new ListTemplate
            {
                Id = FakeIds.New("lt_"),
                Scope = "mine",
                OwnerId = u.Id,
                Name = name,
                Description = body.Str("description"),
                Fields = fields.Select(ListsCrudEndpoints.ToTemplateField).ToList(),
                SampleRows = body.TryGetProperty("sample_rows", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.Deserialize<List<Dictionary<string, JsonElement>>>(IlJson.Options)!
                    : [],
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            };
            lock (store.Gate) store.Templates.Add(template);
            return FakeHttp.Json(template, 201);
        });
    }

    private static bool Visible(ListsStore store, FakeUser u, string listId) =>
        store.Lists.TryGetValue(listId, out var l) && l.DeletedAt is null && store.RoleOf(l, u) is not null;

    private static FakeFolder Folder(ListsStore store, FakeUser u, string id)
    {
        lock (store.Gate)
            return store.Folders.TryGetValue(id, out var f) && f.Folder.OwnerId == u.Id ? f : throw FakeHttp.NotFound("That folder doesn't exist.");
    }

    private static string CheckName(string? name)
    {
        var n = name?.Trim() ?? "";
        if (n.Length is 0 or > 80) throw FakeHttp.Validation("name", "Use 1 to 80 characters.");
        return n;
    }

    private static void CheckUnique(ListsStore store, FakeUser u, string? parent, string name, string? except)
    {
        lock (store.Gate)
            if (store.Folders.Values.Any(f => f.Folder.OwnerId == u.Id && f.Folder.ParentId == parent && f.Folder.Id != except &&
                                               string.Equals(f.Folder.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new FakeHttpException(409, "folder_exists", $"There's already a folder called “{name}” here.");
    }

    private static void DeleteTree(ListsStore store, string id)
    {
        foreach (var child in store.Folders.Values.Where(f => f.Folder.ParentId == id).Select(f => f.Folder.Id).ToList()) DeleteTree(store, child);
        foreach (var l in store.Lists.Values.Where(l => l.FolderId == id))
        {
            l.DeletedAt ??= DateTimeOffset.UtcNow;
            l.FolderId = null;
        }
        store.Folders.Remove(id);
    }
}
