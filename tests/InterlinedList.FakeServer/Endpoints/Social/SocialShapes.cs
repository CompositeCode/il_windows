namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>Contract-shaped JSON for profiles, messages, lists, documents and blog posts.</summary>
internal static class SocialShapes
{
    public static object Owner(FakeUser u) => new
    {
        id = u.Id, handle = u.Handle ?? "", display_name = u.DisplayName, avatar_url = (string?)null, inactive = false,
    };

    /// <summary>A <c>Profile</c> as <paramref name="viewer"/> sees it.</summary>
    public static Dictionary<string, object?> Profile(FakeServerHost host, FakeUser u, FakeUser? viewer, string? mutedUntil = null)
    {
        var s = host.State.Social();
        var p = new Dictionary<string, object?>
        {
            ["id"] = u.Id,
            ["handle"] = u.Handle ?? "",
            ["display_name"] = u.DisplayName,
            ["avatar_url"] = null,
            ["header_url"] = null,
            ["bio"] = u.Bio,
            ["links"] = u.Links.Select(l => new { url = l.Url, label = l.Label, verified = false }).ToList(),
            ["pronouns"] = u.Pronouns,
            ["location_label"] = u.Location,
            ["is_private"] = u.IsPrivate,
            ["noindex"] = false,
            ["inactive"] = false,
            ["redacted"] = false,
            ["counts"] = new
            {
                messages = s.Messages.Count(m => m.Author.Id == u.Id),
                followers = s.Follows.Count(f => f.Followee == u.Id),
                following = s.Follows.Count(f => f.Follower == u.Id),
                lists = s.Lists.Count(l => l.Owner.Id == u.Id),
                documents = s.Documents.Count(d => d.Owner.Id == u.Id),
            },
            ["pinned"] = Array.Empty<object>(),
            ["created_at"] = u.CreatedAt,
        };
        if (viewer is not null && viewer.Id != u.Id)
        {
            p["viewer"] = new
            {
                following = s.IsFollowing(viewer.Id, u.Id) ? "accepted" : s.IsRequested(viewer.Id, u.Id) ? "pending" : "none",
                followed_by = s.IsFollowing(u.Id, viewer.Id),
                blocking = s.Blocks.Contains((viewer.Id, u.Id)),
                muting = s.IsMuting(viewer.Id, u.Id),
            };
        }
        if (mutedUntil is not null) p["muted_until"] = mutedUntil;
        return p;
    }

    public static object Message(FakeSampleMessage m) => new
    {
        id = m.Id,
        kind = m.Kind,
        author = Owner(m.Author),
        visibility = m.Author.IsPrivate ? "followers" : "public",
        status = "published",
        content = m.Content,
        tags = m.Tags.Select(t => new { tag = t, display = t }).ToList(),
        mentions = Array.Empty<object>(),
        media = m.HasMedia
            ? new object[] { new { id = "md_" + m.Id[2..], kind = "image", alt_text = "An image", url = "https://cdn.interlinedlist.com/m/" + m.Id + ".png" } }
            : Array.Empty<object>(),
        link_cards = Array.Empty<object>(),
        counts = new { digs = m.DugBy.Count, replies = 0, pushes = 0, quotes = 0 },
        edited = false,
        edit_count = 0,
        published_at = m.PublishedAt,
        created_at = m.PublishedAt,
        route = $"/@{m.Author.Handle}/m/{m.Id}",
    };

    public static object List(FakeSampleItem l) => new
    {
        id = l.Id,
        owner_id = l.Owner.Id,
        slug = l.Slug,
        title = l.Title,
        description = l.Description,
        visibility = "public",
        source = "native",
        schema_version = 1,
        collaborative = false,
        searchable_rows = false,
        row_count = 3,
        route = $"/@{l.Owner.Handle}/lists/{l.Slug}",
        created_at = l.CreatedAt,
        updated_at = l.CreatedAt,
        tags = l.Tags.Select(t => new { tag = t, display = t }).ToList(),
        owner = new { id = l.Owner.Id, handle = l.Owner.Handle, display_name = l.Owner.DisplayName },
        owner_handle = l.Owner.Handle,
    };

    public static object Document(FakeSampleItem d) => new
    {
        id = d.Id,
        owner_id = d.Owner.Id,
        title = d.Title,
        slug = d.Slug,
        path = "/" + d.Slug,
        visibility = "public",
        version = 1,
        is_template = false,
        my_role = "viewer",
        owner_handle = d.Owner.Handle,
        watching = false,
        owner = Owner(d.Owner),
        route = $"/@{d.Owner.Handle}/docs/{d.Slug}",
        created_at = d.CreatedAt,
        updated_at = d.CreatedAt,
        tags = d.Tags.Select(t => new { tag = t, display = t }).ToList(),
    };

    private static object BlogBlock(FakeBlogPost p) => new
    {
        status = "published",
        slug = p.Slug,
        excerpt = p.Excerpt,
        hero_url = p.HeroUrl,
        hero_alt = p.HeroAlt,
        tags = p.Tags,
        published_at = p.PublishedAt.ToString("O"),
        official = p.IsOfficial,
    };

    private static object Author(FakeBlogPost p) => p.Owner is { } o
        ? new { handle = o.Handle ?? "", display_name = o.DisplayName, avatar_url = (string?)null }
        : new { handle = "interlinedlist", display_name = "The InterlinedList team", avatar_url = (string?)null };

    /// <summary><c>BlogPost</c> (official) or <c>DocumentMeta</c> (member); with <paramref name="markdown"/>, the full post.</summary>
    public static Dictionary<string, object?> BlogPost(FakeBlogPost p, bool markdown)
    {
        var d = new Dictionary<string, object?>
        {
            ["id"] = p.Id,
            ["owner_id"] = p.Owner?.Id ?? "u_00000000000000000000000000",
            ["title"] = p.Title,
            ["slug"] = p.Slug,
            ["path"] = "/" + p.Slug,
            ["visibility"] = "public",
            ["version"] = 1,
            ["is_template"] = false,
            ["blog"] = BlogBlock(p),
            ["my_role"] = "viewer",
            ["owner_handle"] = p.Owner?.Handle ?? "interlinedlist",
            ["route"] = p.IsOfficial ? $"/blog/{p.Slug}" : $"/@{p.Owner!.Handle}/blog/{p.Slug}",
            ["created_at"] = p.PublishedAt,
            ["updated_at"] = p.PublishedAt,
            ["tags"] = p.Tags.Select(t => new { tag = t, display = t }).ToList(),
        };
        if (p.Owner is { } owner) d["owner"] = Owner(owner);
        if (p.IsOfficial) d["author"] = Author(p);
        if (markdown) d["markdown"] = p.Markdown;
        return d;
    }
}
