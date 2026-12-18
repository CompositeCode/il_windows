using InterlinedList.Core.Links;
using InterlinedList.Core.Models;

namespace InterlinedList.Presentation.Social;

/// <summary>A blog index card: hero image, title, excerpt, author, date, tags (spec §12).</summary>
public sealed record BlogCard(
    string Id,
    string Slug,
    string Title,
    string? Excerpt,
    string? HeroUrl,
    string? HeroAlt,
    string AuthorName,
    string AuthorHandle,
    DateTimeOffset PublishedAt,
    IReadOnlyList<string> Tags,
    string Route,
    string? MemberHandle)
{
    public bool IsOfficial => MemberHandle is null;
    public bool HasHero => !string.IsNullOrEmpty(HeroUrl);
    public string TagsText => string.Join("  ", Tags.Select(t => "#" + t));
    public string DateText => PublishedAt.ToLocalTime().ToString("MMM d, yyyy");

    /// <summary>The route that opens this post in-app.</summary>
    public AppRoute ToRoute() => MemberHandle is null
        ? new AppRoute.OfficialBlog(Slug, null)
        : new AppRoute.MemberBlog(MemberHandle, Slug, null);

    public static BlogCard From(BlogPost p) => new(
        p.Id, p.Blog?.Slug ?? p.Slug ?? "", p.Title, p.Blog?.Excerpt, p.Blog?.HeroUrl, p.Blog?.HeroAlt,
        p.Author.DisplayName, p.Author.Handle, Published(p.Blog?.PublishedAt, p.CreatedAt),
        TagsOf(p.Blog?.Tags, p.Tags?.Select(t => t.Tag)), p.Route, null);

    public static BlogCard From(DocumentMeta d, string memberHandle) => new(
        d.Id, d.Blog?.Slug ?? d.Slug ?? "", d.Title, d.Blog?.Excerpt, d.Blog?.HeroUrl, d.Blog?.HeroAlt,
        d.Owner?.DisplayName ?? memberHandle, d.Owner?.Handle ?? d.OwnerHandle ?? memberHandle,
        Published(d.Blog?.PublishedAt, d.CreatedAt), TagsOf(d.Blog?.Tags, d.Tags?.Select(t => t.Tag)),
        d.Route, (d.Owner?.Handle ?? d.OwnerHandle ?? memberHandle).ToLowerInvariant());

    internal static DateTimeOffset Published(string? publishedAt, DateTimeOffset fallback) =>
        DateTimeOffset.TryParse(publishedAt, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : fallback;

    internal static IReadOnlyList<string> TagsOf(IEnumerable<string>? blogTags, IEnumerable<string>? docTags) =>
        (blogTags?.Any() == true ? blogTags : docTags ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.TrimStart('#')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
