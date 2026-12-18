using System.Text.RegularExpressions;

namespace InterlinedList.Core.Links;

/// <summary>A native destination for a web route (Links and embeds guide).</summary>
public abstract record AppRoute
{
    public sealed record Profile(string Handle) : AppRoute;
    public sealed record MessageThread(string MessageId, string? Handle) : AppRoute;
    public sealed record ListById(string ListId, string? RowId) : AppRoute;
    public sealed record ListBySlug(string Handle, string Slug) : AppRoute;
    public sealed record DocumentById(string DocumentId) : AppRoute;
    public sealed record DocumentBySlug(string Handle, string Slug) : AppRoute;
    public sealed record MemberBlog(string Handle, string? Slug, string? Tag) : AppRoute;
    public sealed record OfficialBlog(string? Slug, string? Tag) : AppRoute;
    public sealed record Hashtag(string Name) : AppRoute;
    public sealed record ShareLink(string Token) : AppRoute;
    public sealed record Invite(string Token) : AppRoute;
    public sealed record VerifyEmail(string Token) : AppRoute;
    public sealed record ResetPassword(string Token) : AppRoute;
    public sealed record Settings(string Section) : AppRoute;
    public sealed record Conversation(string ConversationId) : AppRoute;
    public sealed record Page(string Name) : AppRoute;
    public sealed record Search(string Query) : AppRoute;
    public sealed record OAuthCallback(string Provider, string? Code, string? State, string? Error) : AppRoute
    {
        /// <summary>Bluesky's authorization server (<c>iss</c>, RFC 9207), handed back with the code.</summary>
        public string? Iss { get; init; }
    }
    public sealed record External(Uri Uri) : AppRoute;
}

/// <summary>Maps <c>route</c> fields, pasted https URLs and <c>interlinedlist://</c> URIs to <see cref="AppRoute"/>s.</summary>
public static partial class LinkRouter
{
    public static readonly Uri WebBase = new("https://interlinedlist.com");

    public static AppRoute? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith('/')) return ParsePath(text, "");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme == "interlinedlist")
        {
            if (uri.Host == "oauth")
            {
                var q = Query(uri.Query);
                return new AppRoute.OAuthCallback(uri.AbsolutePath.Trim('/'), q.GetValueOrDefault("code"),
                    q.GetValueOrDefault("state"), q.GetValueOrDefault("error")) { Iss = q.GetValueOrDefault("iss") };
            }
            return null;
        }
        if ((uri.Scheme == "https" || uri.Scheme == "http") &&
            (uri.Host == WebBase.Host || uri.Host == "www." + WebBase.Host))
            return ParsePath(uri.AbsolutePath, uri.Query) ?? new AppRoute.External(uri);
        return new AppRoute.External(uri);
    }

    public static AppRoute? ParsePath(string path, string query)
    {
        var qIndex = path.IndexOf('?');
        if (qIndex >= 0) { query = path[qIndex..]; path = path[..qIndex]; }
        var q = Query(query);
        var seg = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (seg.Length == 0) return new AppRoute.Page("home");

        var first = seg[0];
        string? handle = first.StartsWith('@') ? first[1..] : (first == "u" && seg.Length > 1 ? seg[1] : null);
        if (handle is not null)
        {
            var rest = first == "u" ? seg[2..] : seg[1..];
            if (!HandleRegex().IsMatch(handle)) return null;
            handle = handle.ToLowerInvariant();
            return rest switch
            {
                [] => new AppRoute.Profile(handle),
                ["m", var id] => new AppRoute.MessageThread(id, handle),
                ["lists", var slug] => new AppRoute.ListBySlug(handle, slug),
                ["docs", var slug] => new AppRoute.DocumentBySlug(handle, slug),
                ["blog"] => new AppRoute.MemberBlog(handle, null, null),
                ["blog", "tags", var tag] => new AppRoute.MemberBlog(handle, null, tag),
                ["blog", var slug] => new AppRoute.MemberBlog(handle, slug, null),
                _ => new AppRoute.Profile(handle),
            };
        }

        return seg switch
        {
            ["tags", var tag] => new AppRoute.Hashtag(tag),
            ["blog"] => new AppRoute.OfficialBlog(null, null),
            ["blog", "tags", var tag] => new AppRoute.OfficialBlog(null, tag),
            ["blog", var slug] => new AppRoute.OfficialBlog(slug, null),
            ["lists", var id] => new AppRoute.ListById(id, q.GetValueOrDefault("row")),
            ["docs", var id] => new AppRoute.DocumentById(id),
            ["messages", var id] => new AppRoute.Conversation(id),
            ["s", var token] => new AppRoute.ShareLink(token),
            ["invites", var token] => new AppRoute.Invite(token),
            ["verify-email"] when q.ContainsKey("token") => new AppRoute.VerifyEmail(q["token"]),
            ["reset-password"] when q.ContainsKey("token") => new AppRoute.ResetPassword(q["token"]),
            ["settings"] => new AppRoute.Settings("profile"),
            ["settings", var section] => new AppRoute.Settings(section),
            ["search"] => new AppRoute.Search(q.GetValueOrDefault("q") ?? ""),
            ["notifications" or "bookmarks" or "drafts" or "scheduled" or "published" or "lists" or "docs"] => new AppRoute.Page(seg[0]),
            _ => null,
        };
    }

    /// <summary>Absolute web URL for a <c>route</c> path.</summary>
    public static Uri ToWebUrl(string route) => new(WebBase, route);

    private static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(i < 0 ? pair : pair[..i]);
            var value = i < 0 ? "" : Uri.UnescapeDataString(pair[(i + 1)..].Replace('+', ' '));
            result[key] = value;
        }
        return result;
    }

    [GeneratedRegex("^[A-Za-z0-9_]{3,30}$")]
    private static partial Regex HandleRegex();
}
