using InterlinedList.Core.Models;

namespace InterlinedList.FakeServer.Endpoints.Documents;

/// <summary>Blog-post settings of a fake document.</summary>
public sealed class FakeBlog
{
    public string Status { get; set; } = "draft";
    public string Slug { get; set; } = "";
    public string? Excerpt { get; set; }
    public string? HeroMediaId { get; set; }
    public string? HeroUrl { get; set; }
    public string? HeroAlt { get; set; }
    public List<string> Tags { get; set; } = new();
    public string? PublishAt { get; set; }
    public string? PublishedAt { get; set; }
    public string? AnnounceText { get; set; }
    public bool Announced { get; set; }
    public System.Text.Json.JsonElement? AnnounceSyndication { get; set; }
}

public sealed class FakeDocVersion
{
    public required string Id { get; init; }
    public string? Label { get; init; }
    public required string Kind { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public string? Markdown { get; init; }
}

/// <summary>A document on the fake server.</summary>
public sealed class FakeDoc : IDisposable
{
    public required string Id { get; init; }
    public required string OwnerId { get; init; }
    public string? FolderId { get; set; }
    public string Title { get; set; } = "";
    public string? Slug { get; set; }
    public string Visibility { get; set; } = "private";
    public long Version { get; set; } = 1;
    public string Markdown { get; set; } = "";
    public bool IsTemplate { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string SchemaVersion { get; set; } = DocStore.DefaultSchemaVersion;
    public FakeBlog? Blog { get; set; }
    public HashSet<string> Watchers { get; } = new();
    /// <summary>user id → role (viewer, commenter, editor, manager).</summary>
    public Dictionary<string, string> Grants { get; } = new();
    public YjsDocument Yjs { get; set; } = new();
    public string Watermark { get; set; } = "0";
    public int UpdatesSinceSnapshot { get; set; }
    public List<FakeDocVersion> Versions { get; } = new();
    public List<DocComment> Comments { get; } = new();

    public void Dispose() => Yjs.Dispose();
}

/// <summary>Everything the fake documents API knows. Tests read and change it directly.</summary>
public sealed class DocStore
{
    /// <summary>The <c>schema_version</c> in tools/contracts/doc-schema.json (what the editor bundle targets).</summary>
    public const string DefaultSchemaVersion = "2c49a993b4be5d6b";

    public object Gate { get; } = new();
    public Dictionary<string, FakeDoc> Docs { get; } = new();
    public Dictionary<string, DocFolder> Folders { get; } = new();

    /// <summary>What <c>/v1/doc-schema.json</c> reports (change it to simulate a schema the app doesn't know).</summary>
    public string SchemaVersion { get; set; } = DefaultSchemaVersion;

    /// <summary>Free plan document limit (templates excluded, blog posts included).</summary>
    public int FreeDocumentLimit { get; set; } = 5;

    /// <summary>Runs before a Markdown write checks If-Match (tests use it to simulate a concurrent writer).</summary>
    public Action<FakeDoc>? BeforeContentWrite { get; set; }

    /// <summary>Automatic versions are saved every this many collaborative updates.</summary>
    public int UpdatesPerSnapshot { get; set; } = 200;

    private long _watermark;

    /// <summary>Watermarks are integers shared across documents.</summary>
    public string NextWatermark() => Interlocked.Increment(ref _watermark).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public FakeDoc? Find(string id)
    {
        lock (Gate) return Docs.GetValueOrDefault(id);
    }

    public FakeDoc? FindByTitle(string title)
    {
        lock (Gate) return Docs.Values.FirstOrDefault(d => d.Title == title);
    }

    public long OwnedCount(string userId)
    {
        lock (Gate) return Docs.Values.LongCount(d => d.OwnerId == userId && d.DeletedAt is null && !d.IsTemplate);
    }

    /// <summary>The role a user has on a document, or null when they can't see it.</summary>
    public static string? RoleOf(FakeDoc doc, string? userId)
    {
        if (userId is not null && doc.OwnerId == userId) return "owner";
        if (userId is not null && doc.Grants.TryGetValue(userId, out var role)) return role;
        if (doc.Visibility == "public" && doc.DeletedAt is null) return "viewer";
        return null;
    }

    public static int Rank(string? role) => role switch
    {
        "owner" => 4,
        "manager" => 3,
        "editor" => 2,
        "commenter" => 1,
        "viewer" => 0,
        _ => -1,
    };

    public bool IsTemplateFolder(string? folderId)
    {
        if (folderId is null) return false;
        lock (Gate)
        {
            while (folderId is not null && Folders.TryGetValue(folderId, out var f))
            {
                if (f.IsTemplates == true || f.Name == "_templates") return true;
                folderId = f.ParentId;
            }
        }
        return false;
    }

    /// <summary>"/Work/Notes/Plan": the folder path plus the title.</summary>
    public string PathOf(FakeDoc doc)
    {
        var parts = new List<string> { doc.Title };
        var folderId = doc.FolderId;
        lock (Gate)
        {
            while (folderId is not null && Folders.TryGetValue(folderId, out var f))
            {
                parts.Insert(0, f.Name);
                folderId = f.ParentId;
            }
        }
        return "/" + string.Join("/", parts);
    }
}
