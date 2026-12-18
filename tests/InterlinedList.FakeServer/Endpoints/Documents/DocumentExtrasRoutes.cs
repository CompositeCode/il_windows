using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static InterlinedList.FakeServer.Endpoints.Documents.DocMapping;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Versions, comments, export and blog publishing.</summary>
internal static class DocumentExtrasRoutes
{
    private static readonly Regex SlugPattern = new("^[a-z0-9][a-z0-9-]{0,119}$");

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.Docs();

        // ── Versions ──

        app.MapGet("/v1/documents/{id}/versions", (HttpContext ctx, string id) =>
        {
            var u = CoreEndpoints.TryUser(ctx, host);
            var (doc, _) = Load(host, id, u, "viewer");
            List<DocumentVersion> versions;
            lock (store.Gate) versions = doc.Versions.OrderByDescending(v => v.CreatedAt).Select(v => ToModel(doc, v)).ToList();
            return FakeHttp.Page(ctx, versions);
        });

        app.MapPost("/v1/documents/{id}/versions", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "editor");
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var label = body.ValueKind == JsonValueKind.Object ? body.Str("label") : null;
            if (label is { Length: > 200 }) throw FakeHttp.Validation("label", "Up to 200 characters.");
            var version = AddVersion(host, doc, "named", label, u.Id);
            return FakeHttp.Json(ToModel(doc, version), 201);
        });

        app.MapGet("/v1/documents/{id}/versions/{vid}", (HttpContext ctx, string id, string vid) =>
        {
            var u = CoreEndpoints.TryUser(ctx, host);
            var (doc, _) = Load(host, id, u, "viewer");
            FakeDocVersion v;
            lock (store.Gate) v = doc.Versions.FirstOrDefault(x => x.Id == vid) ?? throw FakeHttp.NotFound();
            var model = ToModel(doc, v);
            return FakeHttp.Json(new DocumentVersionWithMarkdown
            {
                Id = model.Id, DocumentId = model.DocumentId, Label = model.Label, Kind = model.Kind, CreatedBy = model.CreatedBy,
                CreatedAt = model.CreatedAt, SnapshotKey = model.SnapshotKey, HasContent = model.HasContent, Markdown = v.Markdown,
            });
        });

        app.MapPost("/v1/documents/{id}/versions/{vid}/restore", (HttpContext ctx, string id, string vid) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "editor");
            FakeDocVersion v;
            lock (store.Gate) v = doc.Versions.FirstOrDefault(x => x.Id == vid) ?? throw FakeHttp.NotFound();
            if (v.Markdown is null) throw new FakeHttpException(409, "snapshot_unavailable", "This version has no stored content.");
            if (v.Markdown == doc.Markdown)
                return FakeHttp.Json(new DocumentVersionRestored { Status = "unchanged", VersionId = v.Id, Changed = false });
            AddVersion(host, doc, "auto", "Before restore", u.Id, doc.Markdown);
            WriteContent(host, doc, v.Markdown, u.Id);
            return FakeHttp.Json(new DocumentVersionRestored { Status = "restored", VersionId = v.Id, Changed = true, Version = doc.Version });
        });

        // ── Comments ──

        app.MapGet("/v1/documents/{id}/comments", (HttpContext ctx, string id) =>
        {
            var u = CoreEndpoints.TryUser(ctx, host);
            var (doc, _) = Load(host, id, u, "viewer");
            var includeResolved = ctx.Request.Query["include_resolved"].ToString() == "true";
            List<DocComment> comments;
            lock (store.Gate)
            {
                var resolvedThreads = doc.Comments.Where(c => c.ParentId is null && c.ResolvedAt is not null).Select(c => c.Id).ToHashSet();
                comments = doc.Comments
                    .Where(c => includeResolved || (c.ResolvedAt is null && (c.ParentId is null || !resolvedThreads.Contains(c.ParentId))))
                    .OrderBy(c => c.CreatedAt, StringComparer.Ordinal).ToList();
            }
            return FakeHttp.Page(ctx, comments);
        });

        app.MapPost("/v1/documents/{id}/comments", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "commenter");
            var body = await FakeHttp.BodyAsync(ctx);
            var text = body.Str("body")?.Trim() ?? "";
            if (text.Length is 0 or > 5000) throw FakeHttp.Validation("body", "1–5,000 characters.");
            var parentId = body.Str("parent_id");
            string? quote = null;
            if (body.TryGetProperty("anchor", out var anchor) && anchor.ValueKind == JsonValueKind.Object)
            {
                quote = anchor.Str("quote");
                if (quote is { Length: > 500 }) throw FakeHttp.Validation("anchor.quote", "Up to 500 characters.");
            }
            lock (store.Gate)
            {
                if (parentId is not null && doc.Comments.All(c => c.Id != parentId)) throw FakeHttp.NotFound("That comment doesn't exist.");
            }
            var comment = new DocComment
            {
                Id = FakeIds.New("dcm_"),
                ParentId = parentId,
                Body = text,
                Author = new DocCommentAuthor { Id = u.Id, Handle = u.Handle ?? "", DisplayName = u.DisplayName },
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                Anchor = parentId is null && quote is not null ? new DocCommentAnchor { Quote = quote } : null,
            };
            lock (store.Gate) doc.Comments.Add(comment);
            return FakeHttp.Json(comment, 201);
        });

        app.MapPatch("/v1/documents/{id}/comments/{cid}", async (HttpContext ctx, string id, string cid) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "commenter");
            var body = await FakeHttp.BodyAsync(ctx);
            DocComment comment;
            lock (store.Gate) comment = doc.Comments.FirstOrDefault(c => c.Id == cid) ?? throw FakeHttp.NotFound();
            if (comment.Author.Id != u.Id) throw new FakeHttpException(403, "forbidden", "You can only edit your own comments.");
            comment.Body = body.Str("body")?.Trim() is { Length: > 0 } b ? b : throw FakeHttp.Validation("body", "Required.");
            return FakeHttp.Json(comment);
        });

        app.MapDelete("/v1/documents/{id}/comments/{cid}", (HttpContext ctx, string id, string cid) =>
        {
            var u = ctx.Writer(host);
            var (doc, role) = Load(host, id, u, "commenter");
            lock (store.Gate)
            {
                var comment = doc.Comments.FirstOrDefault(c => c.Id == cid) ?? throw FakeHttp.NotFound();
                if (comment.Author.Id != u.Id && DocStore.Rank(role) < DocStore.Rank("manager"))
                    throw new FakeHttpException(403, "forbidden", "Only the author or a manager can delete this comment.");
                doc.Comments.RemoveAll(c => c.Id == cid || c.ParentId == cid);
            }
            return FakeHttp.NoContent();
        });

        app.MapPost("/v1/documents/{id}/comments/{cid}/resolve", async (HttpContext ctx, string id, string cid) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "commenter");
            var body = ctx.Request.ContentLength > 0 ? await FakeHttp.BodyAsync(ctx) : default;
            var resolved = body.ValueKind != JsonValueKind.Object || body.Bool("resolved") != false;
            DocComment comment;
            lock (store.Gate)
            {
                comment = doc.Comments.FirstOrDefault(c => c.Id == cid) ?? throw FakeHttp.NotFound();
                comment.ResolvedAt = resolved ? DateTimeOffset.UtcNow.ToString("O") : null;
            }
            return FakeHttp.Json(new DocCommentResolved { Id = comment.Id, ResolvedAt = comment.ResolvedAt });
        });

        // ── Export ──

        app.MapGet("/v1/documents/{id}/export", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            var (doc, _) = Load(host, id, u, "viewer");
            var format = ctx.Request.Query["format"].ToString() is { Length: > 0 } f ? f : "md";
            var fileName = (doc.Slug ?? Regex.Replace(doc.Title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-')) is { Length: > 0 } n ? n : "document";
            switch (format)
            {
                case "md":
                    ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}.md\"";
                    return Results.Bytes(Encoding.UTF8.GetBytes(doc.Markdown), "text/markdown; charset=utf-8");
                case "html":
                {
                    var inline = ctx.Request.Query["inline"].ToString() == "true";
                    ctx.Response.Headers.ContentDisposition = $"{(inline ? "inline" : "attachment")}; filename=\"{fileName}.html\"";
                    var blocks = doc.Markdown.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                        .Select(b => b.StartsWith('#')
                            ? $"<h{Math.Min(6, b.TakeWhile(c => c == '#').Count())}>{WebUtility.HtmlEncode(b.TrimStart('#').Trim())}</h{Math.Min(6, b.TakeWhile(c => c == '#').Count())}>"
                            : $"<p>{WebUtility.HtmlEncode(b.Trim())}</p>");
                    var html = $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(doc.Title)}</title></head><body>{string.Concat(blocks)}</body></html>";
                    return Results.Bytes(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
                }
                case "pdf":
                {
                    var job = host.State.AddJob(u, "export", ["document"], "pdf", "document:" + doc.Id, host);
                    return FakeHttp.Json(new ExportQueued { ExportId = job.Id, Status = job.Status }, 202);
                }
                default:
                    throw FakeHttp.Validation("format", "md, html or pdf.");
            }
        });

        // ── Blog publishing (owner only) ──

        app.MapPost("/v1/documents/{id}/publish", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "owner");
            if (!u.EmailVerified) throw new FakeHttpException(403, "email_unverified", "Verify your email address to publish.");
            var body = await FakeHttp.BodyAsync(ctx);

            var slug = body.Str("slug") ?? Regex.Replace(doc.Title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (!SlugPattern.IsMatch(slug)) throw FieldError("slug", "invalid", "Lowercase letters, numbers and hyphens.");
            var excerpt = body.Str("excerpt");
            if (excerpt is { Length: > 500 }) throw FakeHttp.Validation("excerpt", "Up to 500 characters.");
            var tags = body.StrList("tags");
            if (tags.Count > 10) throw FakeHttp.Validation("tags", "Up to 10 tags.");
            DateTimeOffset? publishAt = body.Str("publish_at") is { } pa && DateTimeOffset.TryParse(pa, out var at) ? at : null;

            string? heroUrl = null;
            var heroId = body.Str("hero_media_id");
            if (heroId is not null)
            {
                if (!host.State.Store<MediaStore>().Items.TryGetValue(heroId, out var media) || media.OwnerId != u.Id ||
                    media.Media.Status != "ready" || media.Media.Kind != "image")
                    throw FieldError("hero_media_id", "invalid", "Use one of your own ready images.");
                heroUrl = media.Media.Url;
            }

            lock (store.Gate)
            {
                if (store.Docs.Values.Any(d => d != doc && d.OwnerId == u.Id && d.Blog is { Status: not "draft" } b && b.Slug == slug))
                    throw new FakeHttpException(409, "slug_taken", "You already have a post at that address.");
                var blog = doc.Blog ??= new FakeBlog();
                blog.Slug = slug;
                blog.Excerpt = excerpt;
                blog.Tags = tags;
                blog.HeroMediaId = heroId;
                blog.HeroUrl = heroUrl;
                blog.HeroAlt = heroId is not null && host.State.Store<MediaStore>().Items.TryGetValue(heroId, out var hm) ? hm.Media.AltText : null;
                // Any announce object (even {}) posts an announcement; null or absent doesn't.
                if (body.TryGetProperty("announce", out var announce) && announce.ValueKind == JsonValueKind.Object)
                {
                    blog.Announced = true;
                    blog.AnnounceText = announce.Str("text");
                    blog.AnnounceSyndication = announce.TryGetProperty("syndication", out var syn) ? syn.Clone() : null;
                }
                if (publishAt is { } when && when > DateTimeOffset.UtcNow.AddSeconds(30))
                {
                    blog.Status = "scheduled";
                    blog.PublishAt = when.ToUniversalTime().ToString("O");
                }
                else
                {
                    blog.Status = "published";
                    blog.PublishAt = null;
                    blog.PublishedAt ??= DateTimeOffset.UtcNow.ToString("O");
                    doc.Visibility = "public"; // publishing now makes the document public
                }
                doc.UpdatedAt = DateTimeOffset.UtcNow;
            }
            return FakeHttp.Json(Meta(host, doc, u));
        });

        app.MapDelete("/v1/documents/{id}/publish", (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "owner");
            lock (store.Gate)
            {
                if (doc.Blog is { } b)
                {
                    b.Status = "draft";
                    b.PublishAt = null;
                }
            }
            return FakeHttp.NoContent();
        });
    }
}
