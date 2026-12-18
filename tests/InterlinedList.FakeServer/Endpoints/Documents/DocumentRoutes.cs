using System.Text.Json;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static InterlinedList.FakeServer.Endpoints.Documents.DocMapping;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Documents: list, create, from-template, tree, templates, get, patch, delete, restore, sync, doc-schema.</summary>
internal static class DocumentRoutes
{
    private static readonly string[] DefaultTemplates = ["Recipe", "Meeting Notes", "Release Notes", "Decision Record", "Retrospective"];
    private static readonly string[] Visibilities = ["private", "link", "org", "public"];

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.Docs();

        app.MapGet("/v1/documents", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var scope = ctx.Request.Query["scope"].ToString() is { Length: > 0 } s ? s : "mine";
            var folderId = ctx.Request.Query["folder_id"].ToString();
            var q = ctx.Request.Query["q"].ToString().Trim();
            List<FakeDoc> docs;
            lock (store.Gate)
            {
                IEnumerable<FakeDoc> all = store.Docs.Values.Where(d => !d.IsTemplate);
                all = scope switch
                {
                    "mine" => all.Where(d => d.OwnerId == u.Id && d.DeletedAt is null),
                    "shared" => all.Where(d => d.Grants.ContainsKey(u.Id) && d.DeletedAt is null),
                    "watching" => all.Where(d => d.Watchers.Contains(u.Id) && d.DeletedAt is null && DocStore.RoleOf(d, u.Id) is not null),
                    "all" => all.Where(d => (d.OwnerId == u.Id || d.Grants.ContainsKey(u.Id)) && d.DeletedAt is null),
                    "trash" => all.Where(d => d.OwnerId == u.Id && d.DeletedAt is not null),
                    _ => throw FakeHttp.Validation("scope", "Unknown scope."),
                };
                if (folderId.Length > 0) all = all.Where(d => d.FolderId == folderId);
                if (q.Length > 0)
                    all = all.Where(d => d.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Markdown.Contains(q, StringComparison.OrdinalIgnoreCase));
                docs = all.OrderByDescending(d => d.UpdatedAt).ToList();
            }
            return FakeHttp.Page(ctx, docs.Select(d => Meta(host, d, u)).ToList());
        });

        app.MapPost("/v1/documents", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var markdown = body.Str("markdown") ?? "";
            if (body.Str("template_id") is { Length: > 0 } templateId)
                markdown = Load(host, templateId, u, "viewer").Doc.Markdown;
            var doc = Create(host, u, body.Str("title"), body.Str("folder_id"), body.Str("visibility"), markdown);
            return FakeHttp.Json(Full(host, doc, u), 201, FakeHttp.ETag(doc.Version));
        });

        app.MapPost("/v1/documents/from-template", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var templateId = body.Str("template_id") ?? throw FakeHttp.Validation("template_id", "Required.");
            var template = Load(host, templateId, u, "viewer").Doc;
            var doc = Create(host, u, body.Str("title") is { Length: > 0 } t ? t : template.Title, body.Str("folder_id"),
                body.Str("visibility"), template.Markdown);
            return FakeHttp.Json(Full(host, doc, u), 201, FakeHttp.ETag(doc.Version));
        });

        app.MapGet("/v1/documents/tree", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            lock (store.Gate)
            {
                return FakeHttp.Json(new DocumentTree
                {
                    Folders = store.Folders.Values.Where(f => f.OwnerId == u.Id).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    Documents = store.Docs.Values.Where(d => d.OwnerId == u.Id && d.DeletedAt is null)
                        .OrderBy(d => d.Title, StringComparer.OrdinalIgnoreCase)
                        .Select(d => new DocumentTreeDocumentsItem
                        {
                            Id = d.Id, Title = d.Title, FolderId = d.FolderId, Visibility = d.Visibility,
                            IsTemplate = d.IsTemplate, UpdatedAt = d.UpdatedAt.ToString("O"),
                        }).ToList(),
                });
            }
        });

        app.MapGet("/v1/documents/templates", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            List<FakeDoc> templates;
            lock (store.Gate)
                templates = store.Docs.Values.Where(d => d.OwnerId == u.Id && d.IsTemplate && d.DeletedAt is null).OrderBy(d => d.Title).ToList();
            return FakeHttp.Json(new { data = templates.Select(d => Meta(host, d, u)).ToList(), page = new { next_cursor = (string?)null, has_more = false } });
        });

        app.MapPost("/v1/documents/templates/seed-defaults", (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var created = new List<string>();
            DocFolder folder;
            lock (store.Gate)
            {
                folder = store.Folders.Values.FirstOrDefault(f => f.OwnerId == u.Id && f.ParentId is null && (f.IsTemplates == true || f.Name == "_templates"))
                         ?? AddFolder(store, u, "_templates", null, true);
            }
            foreach (var title in DefaultTemplates)
            {
                bool exists;
                lock (store.Gate) exists = store.Docs.Values.Any(d => d.OwnerId == u.Id && d.IsTemplate && d.Title == title && d.DeletedAt is null);
                if (exists) continue;
                var doc = Create(host, u, title, folder.Id, "private", $"# {title}\n\nStart your {title.ToLowerInvariant()} here.\n");
                created.Add(doc.Id);
            }
            return FakeHttp.Json(new DocTemplatesSeeded { Created = created }, created.Count > 0 ? 201 : 200);
        });

        app.MapGet("/v1/documents/{id}", (HttpContext ctx, string id) =>
        {
            var u = CoreEndpoints.TryUser(ctx, host);
            var (doc, _) = Load(host, id, u, "viewer");
            return FakeHttp.Json(Full(host, doc, u), 200, FakeHttp.ETag(doc.Version));
        });

        app.MapPatch("/v1/documents/{id}", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "manager");
            var body = await FakeHttp.BodyAsync(ctx);
            lock (store.Gate)
            {
                if (body.Has("title"))
                {
                    var title = body.Str("title")?.Trim() ?? "";
                    if (title.Length is 0 or > 200) throw FakeHttp.Validation("title", "1–200 characters.");
                    doc.Title = title;
                }
                if (body.Has("folder_id"))
                {
                    var folderId = body.Str("folder_id");
                    if (folderId is not null && !(store.Folders.TryGetValue(folderId, out var f) && f.OwnerId == doc.OwnerId))
                        throw FakeHttp.NotFound("That folder doesn't exist.");
                    doc.FolderId = folderId;
                    doc.IsTemplate = store.IsTemplateFolder(folderId);
                }
                if (body.Has("visibility"))
                {
                    var visibility = body.Str("visibility") ?? "";
                    if (!Visibilities.Contains(visibility)) throw FakeHttp.Validation("visibility", "Unknown visibility.");
                    doc.Visibility = visibility;
                }
                if (body.Has("slug"))
                {
                    var slug = body.Str("slug");
                    if (slug is not null && store.Docs.Values.Any(d => d != doc && d.OwnerId == doc.OwnerId && d.Slug == slug))
                        throw new FakeHttpException(409, "slug_taken", "You already have a document at that address.");
                    doc.Slug = slug;
                }
                doc.UpdatedAt = DateTimeOffset.UtcNow;
            }
            return FakeHttp.Json(Meta(host, doc, u));
        });

        app.MapDelete("/v1/documents/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "owner");
            lock (store.Gate)
            {
                doc.DeletedAt = DateTimeOffset.UtcNow;
                if (doc.Blog is { Status: "scheduled" } b) { b.Status = "draft"; b.PublishAt = null; }
            }
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/documents/{id}/restore", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "owner", allowDeleted: true);
            if (doc.DeletedAt is null) return FakeHttp.Json(Meta(host, doc, u));
            CheckLimit(host, u, doc.IsTemplate);
            lock (store.Gate)
            {
                doc.DeletedAt = null;
                doc.UpdatedAt = DateTimeOffset.UtcNow;
            }
            return FakeHttp.Json(Meta(host, doc, u));
        });

        // ── Sync (the app's local cache) ──

        app.MapGet("/v1/documents/sync", (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var since = DateTimeOffset.TryParse(ctx.Request.Query["since"].ToString(), out var s) ? s : DateTimeOffset.MinValue;
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 100) : 100;
            List<FakeDoc> changed;
            lock (store.Gate)
                changed = store.Docs.Values
                    .Where(d => (d.OwnerId == u.Id || d.Grants.ContainsKey(u.Id)) && d.UpdatedAt > since)
                    .OrderBy(d => d.UpdatedAt).Take(limit + 1).ToList();
            var page = changed.Take(limit).ToList();
            var next = page.Count > 0 ? page[^1].UpdatedAt.ToString("O") : ctx.Request.Query["since"].ToString();
            return FakeHttp.Json(new
            {
                data = page.Select(d => Full(host, d, u)).ToList(),
                next_since = next,
                has_more = changed.Count > limit,
            });
        });

        app.MapPost("/v1/documents/sync", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var results = new List<object>();
            var index = 0;
            foreach (var item in body.GetProperty("documents").EnumerateArray())
            {
                try
                {
                    var id = item.Str("id");
                    if (id is null)
                    {
                        var doc = Create(host, u, item.Str("title"), item.Str("folder_id"), null, item.Str("markdown") ?? "");
                        results.Add(new { index, status = 201, id = doc.Id, version = doc.Version, content_hash = Hash(doc.Markdown) });
                    }
                    else if (item.Bool("deleted") == true)
                    {
                        var (doc, _) = Load(host, id, u, "owner");
                        lock (store.Gate) doc.DeletedAt = DateTimeOffset.UtcNow;
                        results.Add(new { index, status = 204, id });
                    }
                    else
                    {
                        var (doc, _) = Load(host, id, u, "editor");
                        if (item.Long("base_version") is { } bv && bv != doc.Version)
                        {
                            results.Add(new
                            {
                                index, status = 409, id, error = new { code = "version_conflict", message = "Changed on the server." },
                                server = new { version = doc.Version, content_hash = Hash(doc.Markdown), markdown = doc.Markdown },
                            });
                        }
                        else
                        {
                            if (item.Str("title") is { Length: > 0 } t) doc.Title = t;
                            var markdown = item.Str("markdown") ?? doc.Markdown;
                            if (markdown != doc.Markdown) WriteContent(host, doc, markdown, u.Id);
                            results.Add(new { index, status = 200, id, version = doc.Version, content_hash = Hash(doc.Markdown) });
                        }
                    }
                }
                catch (FakeHttpException e)
                {
                    results.Add(new { index, status = e.Status, error = new { code = e.Code, message = e.Message } });
                }
                index++;
            }
            return FakeHttp.Json(new { results }, 207);
        });

        // ── The document schema ──

        app.MapGet("/v1/doc-schema.json", () => FakeHttp.Json(new
        {
            schema_version = store.SchemaVersion,
            description = "The InterlinedList collaborative document model (fake).",
            yjs = new { root = new { type = "XmlFragment", name = "default" }, update_encoding = "v1" },
            top_node = "doc",
            nodes = Array.Empty<object>(),
            marks = Array.Empty<object>(),
            markdown = new
            {
                notes = "Markdown is GFM.",
                lossy = new object[]
                {
                    new { node = "image", attrs = new[] { "width", "height" }, note = "Only src, alt and title are kept." },
                    new { mark = "link", attrs = new[] { "target", "rel", "class" }, note = "Only href and title are kept." },
                    new { node = "orderedList", attrs = new[] { "type" }, note = "`start` is kept; the numbering type is not." },
                    new { node = "tableCell", attrs = new[] { "colspan", "rowspan", "colwidth" }, note = "Merged cells are split; widths are dropped." },
                },
                kept = new[] { "paragraph", "heading (levels 1–6)" },
                unparsed = "Kept as literal paragraph text.",
            },
        }));
    }

    /// <summary>Creates a document (or template, inside a templates folder) for the user.</summary>
    public static FakeDoc Create(FakeServerHost host, FakeUser u, string? title, string? folderId, string? visibility, string markdown)
    {
        var store = host.Docs();
        title = title?.Trim() ?? "";
        if (title.Length is 0 or > 200) throw FakeHttp.Validation("title", "1–200 characters.");
        if (visibility is not null && !Visibilities.Contains(visibility)) throw FakeHttp.Validation("visibility", "Unknown visibility.");
        if (System.Text.Encoding.UTF8.GetByteCount(markdown) > MaxMarkdownBytes)
            throw new FakeHttpException(413, "payload_too_large", "Documents can be up to 2 MB of Markdown.");
        lock (store.Gate)
        {
            if (folderId is not null && !(store.Folders.TryGetValue(folderId, out var f) && f.OwnerId == u.Id))
                throw FakeHttp.NotFound("That folder doesn't exist.");
        }
        var isTemplate = store.IsTemplateFolder(folderId);
        CheckLimit(host, u, isTemplate);
        var doc = new FakeDoc
        {
            Id = FakeIds.New("d_"),
            OwnerId = u.Id,
            FolderId = folderId,
            Title = title,
            Visibility = visibility ?? "private",
            Markdown = markdown,
            IsTemplate = isTemplate,
            Yjs = YjsDocument.FromMarkdown(markdown),
        };
        lock (store.Gate)
        {
            if (!doc.Yjs.IsEmpty) doc.Watermark = store.NextWatermark();
            store.Docs[doc.Id] = doc;
        }
        return doc;
    }

    public static DocFolder AddFolder(DocStore store, FakeUser u, string name, string? parentId, bool isTemplates)
    {
        var folder = new DocFolder
        {
            Id = FakeIds.New("f_"),
            OwnerId = u.Id,
            ParentId = parentId,
            Name = name,
            IsTemplates = isTemplates,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        lock (store.Gate) store.Folders[folder.Id] = folder;
        return folder;
    }
}
