using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Fake documents → the contract's shapes, plus access checks.</summary>
internal static class DocMapping
{
    public const int MaxMarkdownBytes = 2_000_000;
    public const int MaxUpdateBytes = 256 * 1024;

    public static DocStore Docs(this FakeServerHost host) => host.State.Store<DocStore>();

    /// <summary>The document if the user may act on it with at least <paramref name="minRole"/>; 404/403 otherwise.</summary>
    public static (FakeDoc Doc, string Role) Load(FakeServerHost host, string id, FakeUser? user, string minRole, bool allowDeleted = false)
    {
        var store = host.Docs();
        var doc = store.Find(id) ?? throw FakeHttp.NotFound("That document doesn't exist.");
        var role = DocStore.RoleOf(doc, user?.Id) ?? throw FakeHttp.NotFound("That document doesn't exist.");
        if (doc.DeletedAt is not null && !(allowDeleted && role == "owner")) throw FakeHttp.NotFound("That document is in the trash.");
        if (DocStore.Rank(role) < DocStore.Rank(minRole))
            throw new FakeHttpException(403, "forbidden", minRole == "owner" ? "Only the owner can do that." : $"You need {minRole} access to do that.");
        return (doc, role);
    }

    public static DocumentMeta Meta(FakeServerHost host, FakeDoc d, FakeUser? viewer)
    {
        var owner = host.State.UserById(d.OwnerId);
        return new DocumentMeta
        {
            Id = d.Id,
            OwnerId = d.OwnerId,
            FolderId = d.FolderId,
            Title = d.Title,
            Slug = d.Slug,
            Path = host.Docs().PathOf(d),
            Visibility = d.Visibility,
            Version = d.Version,
            ContentHash = Hash(d.Markdown),
            WordCount = WordCount(d.Markdown),
            IsTemplate = d.IsTemplate,
            Blog = d.Blog is { } b ? new DocumentMetaBlog
            {
                Status = b.Status, Slug = b.Slug, Excerpt = b.Excerpt, HeroMediaId = b.HeroMediaId, HeroUrl = b.HeroUrl,
                HeroAlt = b.HeroAlt, Tags = b.Tags.ToList(), PublishAt = b.PublishAt, PublishedAt = b.PublishedAt,
                Announce = b.Announced ? new DocumentMetaBlogAnnounce { Text = b.AnnounceText, Syndication = b.AnnounceSyndication } : null,
            } : null,
            MyRole = DocStore.RoleOf(d, viewer?.Id),
            OwnerHandle = owner?.Handle,
            Watching = viewer is null ? null : d.Watchers.Contains(viewer.Id),
            Route = Route(d, owner),
            CreatedAt = d.CreatedAt,
            UpdatedAt = d.UpdatedAt,
            Tags = new List<DocumentMetaTagsItem>(),
            BacklinkCount = 0,
        };
    }

    public static GetDocumentsIdResponse Full(FakeServerHost host, FakeDoc d, FakeUser? viewer)
    {
        var meta = Meta(host, d, viewer);
        var owner = host.State.UserById(d.OwnerId);
        return new GetDocumentsIdResponse
        {
            Id = meta.Id,
            OwnerId = meta.OwnerId,
            FolderId = meta.FolderId,
            Title = meta.Title,
            Slug = meta.Slug,
            Path = meta.Path,
            Visibility = meta.Visibility,
            Version = meta.Version,
            ContentHash = meta.ContentHash,
            WordCount = meta.WordCount,
            IsTemplate = meta.IsTemplate,
            Blog = d.Blog is { } b ? new GetDocumentsIdResponseBlog
            {
                Status = b.Status, Slug = b.Slug, Excerpt = b.Excerpt, HeroMediaId = b.HeroMediaId, HeroUrl = b.HeroUrl,
                HeroAlt = b.HeroAlt, Tags = b.Tags.ToList(), PublishAt = b.PublishAt, PublishedAt = b.PublishedAt,
            } : null,
            MyRole = meta.MyRole,
            OwnerHandle = meta.OwnerHandle,
            Watching = meta.Watching,
            Owner = owner is null ? null : new GetDocumentsIdResponseOwner { Id = owner.Id, Handle = owner.Handle ?? "", DisplayName = owner.DisplayName },
            Route = meta.Route,
            CreatedAt = meta.CreatedAt,
            UpdatedAt = meta.UpdatedAt,
            Tags = new List<GetDocumentsIdResponseTagsItem>(),
            BacklinkCount = 0,
            Markdown = d.Markdown,
            SchemaVersion = d.SchemaVersion,
        };
    }

    public static string Route(FakeDoc d, FakeUser? owner) =>
        d.Blog is { Status: "published" } b && owner?.Handle is { } h ? $"/@{h}/blog/{b.Slug}" : $"/docs/{d.Id}";

    public static string? Hash(string markdown) =>
        markdown.Length == 0 ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(markdown)))[..16].ToLowerInvariant();

    public static long WordCount(string markdown) =>
        markdown.Split((char[])[' ', '\n', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).LongLength;

    public static FakeHttpException FieldError(string field, string code, string message) =>
        new(422, "validation_failed", "Check the highlighted fields.",
            new { fields = new[] { new { field, code, message } } });

    public static async Task<byte[]> ReadBytesAsync(HttpContext ctx)
    {
        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>Publishes <c>doc.update</c> for an update the server stored.</summary>
    public static void PublishUpdate(FakeServerHost host, FakeDoc doc, byte[] update, string watermark, string previous, string? actor) =>
        host.Realtime.Publish($"doc/{doc.Id}", "doc.update", new
        {
            update = Convert.ToBase64String(update),
            watermark,
            prev_watermark = previous,
            actor,
        });

    /// <summary>Replaces the content with Markdown (content writes, restores), bumping the version.</summary>
    public static void WriteContent(FakeServerHost host, FakeDoc doc, string markdown, string? actor)
    {
        var store = host.Docs();
        byte[]? update;
        string previous, watermark;
        lock (store.Gate)
        {
            doc.Markdown = markdown;
            doc.Version++;
            doc.UpdatedAt = DateTimeOffset.UtcNow;
            update = doc.Yjs.ReplaceWithMarkdown(markdown);
            previous = doc.Watermark;
            watermark = update is null ? previous : doc.Watermark = store.NextWatermark();
        }
        if (update is not null) PublishUpdate(host, doc, update, watermark, previous, actor);
    }

    public static FakeDocVersion AddVersion(FakeServerHost host, FakeDoc doc, string kind, string? label, string? createdBy, string? markdown = null)
    {
        var version = new FakeDocVersion
        {
            Id = FakeIds.New("dv_"),
            Kind = kind,
            Label = label,
            CreatedBy = createdBy,
            Markdown = markdown ?? doc.Markdown,
        };
        lock (host.Docs().Gate) doc.Versions.Add(version);
        host.Realtime.Publish($"doc/{doc.Id}", "doc.version_created", new
        {
            document_id = doc.Id,
            version_id = version.Id,
            kind = kind == "named" ? "named" : label == "Before restore" ? "restore" : "auto",
        });
        return version;
    }

    public static DocumentVersion ToModel(FakeDoc doc, FakeDocVersion v) => new()
    {
        Id = v.Id,
        DocumentId = doc.Id,
        Label = v.Label,
        Kind = v.Kind,
        CreatedBy = v.CreatedBy,
        CreatedAt = v.CreatedAt.ToString("O"),
        SnapshotKey = v.Markdown is null ? null : "snap/" + v.Id,
        HasContent = v.Markdown is not null,
    };

    /// <summary>Free plan: owned documents (templates excluded) against the limit.</summary>
    public static void CheckLimit(FakeServerHost host, FakeUser user, bool isTemplate)
    {
        if (isTemplate || user.Plan != "free") return;
        var store = host.Docs();
        if (store.OwnedCount(user.Id) >= store.FreeDocumentLimit)
            throw new FakeHttpException(403, "limit_reached",
                $"Free plan: {store.FreeDocumentLimit} of {store.FreeDocumentLimit} documents used. Upgrade to Standard to create more.");
    }
}
