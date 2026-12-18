using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>
/// <c>GET /v1/search</c> over the sample data with simple contains matching and the documented
/// operators (messages only page), plus trending tags when no other fake serves them.
/// </summary>
public static partial class SearchEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Social();

        app.MapGet("/v1/search", (HttpContext ctx) =>
        {
            var viewer = CoreEndpoints.TryUser(ctx, host);
            var q = ctx.Request.Query["q"].ToString();
            if (string.IsNullOrWhiteSpace(q)) throw FakeHttp.Validation("q", "Enter something to search for.");
            var type = ctx.Request.Query["type"].ToString() is { Length: > 0 } t ? t : "messages";
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 100) : 25;
            var query = Parse(q);

            lock (state.Gate)
            {
                bool Hidden(FakeUser author) =>
                    viewer is not null && author.Id != viewer.Id && (store.IsBlocked(viewer.Id, author.Id) || store.IsMuting(viewer.Id, author.Id));

                switch (type)
                {
                    case "messages":
                    {
                        if (query.Words.Count == 0 && query.Phrases.Count == 0 && query.From is null && query.Tags.Count == 0 && !query.HasMedia
                            && query.Before is null && query.After is null)
                            return Results(type, Array.Empty<object>(), null, false);
                        var matches = store.Messages
                            .Where(m => !m.Author.IsPrivate || viewer is not null && (viewer.Id == m.Author.Id || store.IsFollowing(viewer.Id, m.Author.Id)))
                            .Where(m => !Hidden(m.Author))
                            .Where(m => query.From is null || string.Equals(m.Author.Handle, query.From, StringComparison.OrdinalIgnoreCase))
                            .Where(m => query.Tags.All(tag => m.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
                            .Where(m => !query.HasMedia || m.HasMedia)
                            .Where(m => query.Before is null || m.PublishedAt < query.Before)
                            .Where(m => query.After is null || m.PublishedAt >= query.After)
                            .Where(m => query.Words.All(w => m.Content.Contains(w, StringComparison.OrdinalIgnoreCase)))
                            .Where(m => query.Phrases.All(p => m.Content.Contains(p, StringComparison.OrdinalIgnoreCase)))
                            .OrderByDescending(m => m.PublishedAt)
                            .ToList();
                        var offset = 0;
                        var cursor = ctx.Request.Query["cursor"].ToString();
                        if (cursor.Length > 0 && !int.TryParse(cursor.TrimStart('c'), out offset))
                            throw FakeHttp.Error(400, "invalid_cursor", "That cursor isn't valid.");
                        var page = matches.Skip(offset).Take(limit).Select(SocialShapes.Message).ToList();
                        var more = offset + limit < matches.Count;
                        return Results(type, page, more ? "c" + (offset + limit) : null, more);
                    }
                    case "people":
                    {
                        var text = query.Plain.TrimStart('@');
                        var matches = state.Users
                            .Where(u => u.Handle is not null && (viewer is null || !store.IsBlocked(viewer.Id, u.Id)))
                            .Where(u => u.Handle!.Contains(text, StringComparison.OrdinalIgnoreCase) || u.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase))
                            .OrderBy(u => u.Handle!.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(u => u.Handle)
                            .ToList();
                        return Best(type, matches.Select(u => (object)SocialShapes.Profile(host, u, viewer)).ToList(), limit);
                    }
                    case "tags":
                    {
                        var tagText = q.Trim().TrimStart('#').ToLowerInvariant();
                        var uses = store.Messages.SelectMany(m => m.Tags)
                            .Concat(store.BlogPosts.SelectMany(p => p.Tags))
                            .GroupBy(x => x.ToLowerInvariant())
                            .Where(g => g.Key.Contains(tagText))
                            .OrderBy(g => g.Key.StartsWith(tagText) ? 0 : 1).ThenByDescending(g => g.Count())
                            .Select(g => (object)new { tag = g.Key, uses = g.Count() })
                            .ToList();
                        return Best(type, uses, limit);
                    }
                    case "lists" or "documents":
                    {
                        var items = type == "lists" ? store.Lists : store.Documents;
                        var extraTag = ctx.Request.Query["tag"].ToString();
                        var tags = query.Tags.ToList();
                        if (extraTag.Length > 0) tags.Add(extraTag.TrimStart('#'));
                        var text = query.Plain;
                        var matches = items
                            .Where(i => !Hidden(i.Owner))
                            .Where(i => tags.All(tag => i.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
                            .Where(i => text.Length == 0 && tags.Count > 0 || i.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                                        || (i.Description?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
                            .ToList();
                        return Best(type, matches.Select(i => type == "lists" ? SocialShapes.List(i) : SocialShapes.Document(i)).ToList(), limit);
                    }
                    default:
                        throw FakeHttp.Validation("type", "Unknown type.");
                }
            }
        });

        SocialEndpoints.MapGetIfAbsent(app, "/v1/tags/trending", (HttpContext ctx) =>
        {
            var window = ctx.Request.Query["window"].ToString() is { Length: > 0 } w ? w : "day";
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? Math.Clamp(l, 1, 50) : 10;
            lock (state.Gate)
            {
                var data = store.Messages
                    .SelectMany(m => m.Tags.Select(t => (Tag: t.ToLowerInvariant(), Author: m.Author.Id)))
                    .GroupBy(x => x.Tag)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                    .Take(limit)
                    .Select(g => new { tag = g.Key, display = g.Key, uses = g.Count(), authors = g.Select(x => x.Author).Distinct().Count(), route = "/tags/" + g.Key })
                    .ToList();
                return FakeHttp.Json(new { window, data });
            }
        });
    }

    private static IResult Results(string type, IEnumerable<object> data, string? next, bool hasMore) =>
        FakeHttp.Json(new { type, data = data.ToList(), page = new { next_cursor = next, has_more = hasMore } });

    /// <summary>Non-message types: the best <paramref name="limit"/> matches, <c>has_more</c> when more matched.</summary>
    private static IResult Best(string type, List<object> matches, int limit) =>
        Results(type, matches.Take(limit), null, matches.Count > limit);

    private sealed record SearchQuery(List<string> Words, List<string> Phrases, string? From, List<string> Tags, bool HasMedia,
        DateTimeOffset? Before, DateTimeOffset? After, string Plain);

    private static SearchQuery Parse(string q)
    {
        var phrases = PhraseRegex().Matches(q).Select(m => m.Groups[1].Value).Where(p => p.Length > 0).ToList();
        var rest = PhraseRegex().Replace(q, " ");
        var words = new List<string>();
        var tags = new List<string>();
        var plainParts = new List<string>();
        string? from = null;
        var hasMedia = false;
        DateTimeOffset? before = null, after = null;
        foreach (var token in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("from:", StringComparison.OrdinalIgnoreCase)) from = token[5..].TrimStart('@');
            else if (token.StartsWith('#') && token.Length > 1) tags.Add(token[1..]);
            else if (token.StartsWith("tag:", StringComparison.OrdinalIgnoreCase)) tags.Add(token[4..].TrimStart('#'));
            else if (token.Equals("has:media", StringComparison.OrdinalIgnoreCase)) hasMedia = true;
            else if (token.StartsWith("before:", StringComparison.OrdinalIgnoreCase) && DateTimeOffset.TryParse(token[7..], out var b)) before = b;
            else if (token.StartsWith("after:", StringComparison.OrdinalIgnoreCase) && DateTimeOffset.TryParse(token[6..], out var a)) after = a;
            else { words.Add(token); plainParts.Add(token); }
        }
        var plain = string.Join(' ', plainParts.Concat(phrases));
        // People/lists/documents: a query with nothing left after dropping operators is matched as typed.
        if (plain.Length == 0 && tags.Count == 0) plain = q.Trim();
        return new SearchQuery(words, phrases, from, tags, hasMedia, before, after, plain);
    }

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex PhraseRegex();
}
