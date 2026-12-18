using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static InterlinedList.FakeServer.Endpoints.Documents.DocMapping;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Document folders: list, create, rename/move (no cycles), delete (contents move up), export.</summary>
internal static class FolderRoutes
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.Docs();

        DocFolder Owned(FakeUser u, string id)
        {
            lock (store.Gate)
                return store.Folders.TryGetValue(id, out var f) && f.OwnerId == u.Id ? f : throw FakeHttp.NotFound("That folder doesn't exist.");
        }

        app.MapGet("/v1/doc-folders", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            List<DocFolder> folders;
            lock (store.Gate) folders = store.Folders.Values.Where(f => f.OwnerId == u.Id).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return FakeHttp.Json(new { data = folders, page = new { next_cursor = (string?)null, has_more = false } });
        });

        app.MapPost("/v1/doc-folders", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var name = body.Str("name")?.Trim() ?? "";
            if (name.Length is 0 or > 80) throw FakeHttp.Validation("name", "1–80 characters.");
            var parentId = body.Str("parent_id");
            if (parentId is not null) Owned(u, parentId);
            var folder = DocumentRoutes.AddFolder(store, u, name, parentId, body.Bool("is_templates") == true);
            return FakeHttp.Json(folder, 201);
        });

        app.MapPatch("/v1/doc-folders/{id}", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var folder = Owned(u, id);
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                if (body.Has("name"))
                {
                    var name = body.Str("name")?.Trim() ?? "";
                    if (name.Length is 0 or > 80) throw FakeHttp.Validation("name", "1–80 characters.");
                    folder.Name = name;
                }
                if (body.Has("parent_id"))
                {
                    var parentId = body.Str("parent_id");
                    // Moving into itself or a subfolder is a cycle.
                    for (var p = parentId; p is not null; p = store.Folders.GetValueOrDefault(p)?.ParentId)
                    {
                        if (!store.Folders.TryGetValue(p, out var pf) || pf.OwnerId != u.Id) throw FakeHttp.NotFound("That folder doesn't exist.");
                        if (p == folder.Id) throw FieldError("parent_id", "cycle", "A folder can't move into itself or a subfolder.");
                    }
                    folder.ParentId = parentId;
                }
                folder.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            }
            return FakeHttp.Json(folder);
        });

        app.MapDelete("/v1/doc-folders/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var folder = Owned(u, id);
            lock (store.Gate)
            {
                foreach (var d in store.Docs.Values.Where(d => d.FolderId == folder.Id))
                {
                    d.FolderId = folder.ParentId;
                    d.IsTemplate = store.IsTemplateFolder(d.FolderId);
                }
                foreach (var f in store.Folders.Values.Where(f => f.ParentId == folder.Id)) f.ParentId = folder.ParentId;
                store.Folders.Remove(folder.Id);
            }
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/doc-folders/{id}/export", async (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var folder = Owned(u, id);
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var format = body.ValueKind == System.Text.Json.JsonValueKind.Object ? body.Str("format") ?? "md" : "md";
            var job = host.State.AddJob(u, "export", ["doc_folder"], format, "doc-folder:" + folder.Id, host);
            return FakeHttp.Json(new ExportQueued { ExportId = job.Id, Status = job.Status }, 202);
        });
    }
}
