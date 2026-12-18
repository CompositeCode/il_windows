using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Which documents <c>GET /v1/documents</c> lists.</summary>
public static class DocumentScopes
{
    public const string Mine = "mine";
    public const string Shared = "shared";
    public const string Watching = "watching";
    public const string All = "all";
    public const string Trash = "trash";
}

/// <summary>Document visibility values (<c>org</c> is for organisation documents).</summary>
public static class DocumentVisibility
{
    public const string Private = "private";
    public const string Link = "link";
    public const string Org = "org";
    public const string Public = "public";

    public static string Label(string? visibility) => visibility switch
    {
        Private => "Private",
        Link => "Anyone with the link",
        Org => "Organisation",
        Public => "Public",
        _ => visibility ?? "",
    };
}

/// <summary>A document with its Markdown and the <c>version</c> to send back in <c>If-Match</c>.</summary>
public sealed record DocumentContent(GetDocumentsIdResponse Document, long Version)
{
    public string Markdown => Document.Markdown;
}

/// <summary>
/// The whole document as one Yjs v1 update (<c>GET /v1/documents/{id}/state</c>) and its
/// watermark: the id of the newest stored update, <c>0</c> for none. Not an <c>If-Match</c> value.
/// </summary>
public sealed record DocumentState(byte[] Update, string Watermark);

/// <summary>An export: the file for <c>md</c>/<c>html</c>, or a queued job for <c>pdf</c>.</summary>
public sealed record DocumentExport(byte[]? Content, string? ContentType, string? FileName, ExportQueued? Queued)
{
    public bool IsQueued => Queued is not null;
}

/// <summary>A document-folder export answers <c>202 {export_id}</c>.</summary>
public sealed record FolderExport(ExportQueued Queued);

/// <summary>One syndication target for a blog announcement (<c>announce.syndication.targets</c>).</summary>
public sealed record AnnouncementTarget(string AccountId, string? TargetRef = null);

/// <summary>
/// <c>POST /v1/documents/{id}/publish</c>. <see cref="Announce"/> is sent only when the person
/// ticks "Post an announcement message": any <c>announce</c> object makes the server post one.
/// </summary>
public sealed record PublishRequest
{
    public string? Slug { get; init; }
    public string? Excerpt { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>Null publishes now; a time more than 30 s ahead schedules.</summary>
    public DateTimeOffset? PublishAt { get; init; }
    public string? HeroMediaId { get; init; }
    public bool Announce { get; init; }
    /// <summary>The announcement's text (≤ 1,000); the post URL is appended. Null = the title.</summary>
    public string? AnnounceText { get; init; }
    /// <summary>Cross-post the announcement to these connected accounts.</summary>
    public IReadOnlyList<AnnouncementTarget> CrossPostTargets { get; init; } = [];
    public bool LinkedInLinkAsFirstComment { get; init; }

    /// <summary>The request body: <c>announce</c> is omitted entirely unless <see cref="Announce"/>.</summary>
    public Dictionary<string, object?> ToBody()
    {
        var body = new Dictionary<string, object?> { ["tags"] = Tags.ToList() };
        if (!string.IsNullOrWhiteSpace(Slug)) body["slug"] = Slug;
        body["excerpt"] = string.IsNullOrWhiteSpace(Excerpt) ? null : Excerpt;
        body["hero_media_id"] = HeroMediaId;
        if (PublishAt is { } at) body["publish_at"] = at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        if (Announce)
        {
            var announce = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(AnnounceText)) announce["text"] = AnnounceText.Trim();
            if (CrossPostTargets.Count > 0)
            {
                announce["syndication"] = new Dictionary<string, object?>
                {
                    ["targets"] = CrossPostTargets
                        .Select(t => new Dictionary<string, object?> { ["account_id"] = t.AccountId, ["target_ref"] = t.TargetRef })
                        .ToList(),
                    ["linkedin_link_as_first_comment"] = LinkedInLinkAsFirstComment,
                };
            }
            body["announce"] = announce;
        }
        return body;
    }
}
