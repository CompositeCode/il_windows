using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static InterlinedList.FakeServer.Endpoints.Documents.DocMapping;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Live collaboration (<c>/state</c>, <c>/updates</c>) and Markdown writes (<c>PUT …/content</c>).</summary>
internal static class CollabRoutes
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.Docs();

        app.MapGet("/v1/documents/{id}/state", (HttpContext ctx, string id) =>
        {
            var u = CoreEndpoints.TryUser(ctx, host);
            var (doc, _) = Load(host, id, u, "viewer");
            byte[] state;
            string watermark;
            lock (store.Gate)
            {
                state = doc.Yjs.EncodeState();
                watermark = doc.Watermark;
            }
            ctx.Response.Headers.ETag = $"W/\"{watermark}\"";
            ctx.Response.Headers["X-Doc-Watermark"] = watermark;
            return Results.Bytes(state, "application/octet-stream");
        });

        app.MapPost("/v1/documents/{id}/updates", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "editor");
            var update = await ReadBytesAsync(ctx);
            if (update.Length > MaxUpdateBytes)
                throw new FakeHttpException(413, "payload_too_large", "Updates can be up to 256 KB.");
            string previous, watermark;
            var snapshot = false;
            lock (store.Gate)
            {
                if (!doc.Yjs.TryApply(update))
                    throw FieldError("body", "invalid_yjs_update", "That isn't a Yjs update.");
                previous = doc.Watermark;
                watermark = doc.Watermark = store.NextWatermark();
                doc.Markdown = doc.Yjs.ToMarkdown();
                doc.UpdatedAt = DateTimeOffset.UtcNow;
                if (++doc.UpdatesSinceSnapshot >= store.UpdatesPerSnapshot)
                {
                    doc.UpdatesSinceSnapshot = 0;
                    snapshot = true;
                }
            }
            // Published as it's stored, so other editors may see it before this response.
            PublishUpdate(host, doc, update, watermark, previous, u.Id);
            if (snapshot) AddVersion(host, doc, "auto", null, null);
            return FakeHttp.Json(new { watermark, prev_watermark = previous }, 200, $"W/\"{watermark}\"");
        });

        app.MapPut("/v1/documents/{id}/content", async (HttpContext ctx, string id) =>
        {
            var u = ctx.Writer(host);
            var (doc, _) = Load(host, id, u, "editor");
            store.BeforeContentWrite?.Invoke(doc);
            FakeHttp.CheckIfMatch(ctx, doc.Version, required: true);
            var body = await FakeHttp.BodyAsync(ctx);
            var markdown = body.Str("markdown") ?? throw FakeHttp.Validation("markdown", "Required.");
            if (System.Text.Encoding.UTF8.GetByteCount(markdown) > MaxMarkdownBytes)
                throw new FakeHttpException(413, "payload_too_large", "Documents can be up to 2 MB of Markdown.");
            if (markdown != doc.Markdown)
            {
                // Keep what was there as an automatic version, then write.
                AddVersion(host, doc, "auto", null, u.Id, doc.Markdown);
                WriteContent(host, doc, markdown, u.Id);
            }
            return FakeHttp.Json(Full(host, doc, u), 200, FakeHttp.ETag(doc.Version));
        });
    }
}
