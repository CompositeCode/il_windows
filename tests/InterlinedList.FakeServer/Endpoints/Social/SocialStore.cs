namespace InterlinedList.FakeServer.Endpoints.Social;

/// <summary>State for the fake Social endpoints: blog, follow graph, safety, sample content, notifications and sharing.</summary>
public sealed class SocialStore
{
    public bool Seeded { get; set; }

    public List<FakeBlogPost> BlogPosts { get; } = new();
    public List<(string Email, string Blog)> BlogSubscriptions { get; } = new();

    /// <summary>Accepted follows: (follower id, followee id).</summary>
    public HashSet<(string Follower, string Followee)> Follows { get; } = new();
    /// <summary>Pending requests to private accounts: (requester id, target id).</summary>
    public List<(string Requester, string Target)> FollowRequests { get; } = new();
    public HashSet<(string Blocker, string Blocked)> Blocks { get; } = new();
    public Dictionary<(string Muter, string Muted), DateTimeOffset?> Mutes { get; } = new();
    public List<FakeUserReport> Reports { get; } = new();

    public List<FakeSampleMessage> Messages { get; } = new();
    public List<FakeSampleItem> Lists { get; } = new();
    public List<FakeSampleItem> Documents { get; } = new();

    public List<FakeNotification> Notifications { get; } = new();

    public Dictionary<(string Type, string Id), FakeShare> Shares { get; } = new();

    public bool IsFollowing(string follower, string followee) => Follows.Contains((follower, followee));
    public bool IsRequested(string requester, string target) => FollowRequests.Contains((requester, target));
    public bool IsBlocked(string a, string b) => Blocks.Contains((a, b)) || Blocks.Contains((b, a));
    public bool IsMuting(string muter, string muted) =>
        Mutes.TryGetValue((muter, muted), out var until) && (until is null || until > DateTimeOffset.UtcNow);
}

public sealed class FakeBlogPost
{
    public required string Id { get; init; }
    public required string Slug { get; init; }
    public required string Title { get; init; }
    public required string Markdown { get; init; }
    public string? Excerpt { get; init; }
    public string? HeroUrl { get; init; }
    public string? HeroAlt { get; init; }
    public List<string> Tags { get; init; } = new();
    /// <summary>Null for the official blog's posts (author is the InterlinedList team).</summary>
    public FakeUser? Owner { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public bool IsOfficial => Owner is null;
}

public sealed record FakeUserReport(string Id, string ReporterId, string UserId, string Reason, string? Detail);

public sealed class FakeSampleMessage
{
    public required string Id { get; init; }
    public required FakeUser Author { get; init; }
    public required string Content { get; init; }
    public string Kind { get; init; } = "post";
    public List<string> Tags { get; init; } = new();
    public bool HasMedia { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    /// <summary>Users who dug it.</summary>
    public HashSet<string> DugBy { get; init; } = new();
}

/// <summary>A public list or document shown on profiles and in search.</summary>
public sealed class FakeSampleItem
{
    public required string Id { get; init; }
    public required FakeUser Owner { get; init; }
    public required string Title { get; init; }
    public required string Slug { get; init; }
    public string? Description { get; init; }
    public List<string> Tags { get; init; } = new();
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class FakeNotification
{
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public required string Category { get; init; }
    public required string Title { get; init; }
    public string? Body { get; init; }
    public required string Route { get; init; }
    public string State { get; set; } = "unread";
    public FakeUser? Actor { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>Sharing state for one list, document or folder, keyed by (type, id).</summary>
public sealed class FakeShare
{
    public required string Type { get; init; }
    public required string Id { get; init; }
    public string? OwnerId { get; set; }
    public string Title { get; set; } = "";
    public string Visibility { get; set; } = "private";
    public List<FakeGrant> Grants { get; } = new();
    public List<FakeShareLink> Links { get; } = new();
    public List<FakeInvite> Invites { get; } = new();
    /// <summary>Watchers: user id → mode (<c>digest</c> or <c>immediate</c>).</summary>
    public Dictionary<string, string> Watchers { get; } = new();

    /// <summary>The singular resource type the contract uses in link/invite answers.</summary>
    public string SingularType => Type switch
    {
        "lists" => "list",
        "documents" => "document",
        "list-folders" => "list_folder",
        _ => "doc_folder",
    };

    public string Route => Type switch
    {
        "lists" => "/lists/" + Id,
        "documents" => "/docs/" + Id,
        "list-folders" => "/lists",
        _ => "/docs",
    };
}

public sealed class FakeGrant
{
    public required string Id { get; init; }
    public required FakeUser User { get; init; }
    public required string Role { get; set; }
    public required string GrantedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class FakeShareLink
{
    public required string Id { get; init; }
    public required string Token { get; init; }
    public required string Role { get; init; }
    public string? Password { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public bool IsLive => RevokedAt is null && (ExpiresAt is null || ExpiresAt > DateTimeOffset.UtcNow);
}

public sealed class FakeInvite
{
    public required string Id { get; init; }
    public required string Token { get; init; }
    public required string Email { get; init; }
    public required string Role { get; init; }
    /// <summary><c>pending</c>, <c>accepted</c>, <c>revoked</c> or <c>expired</c>.</summary>
    public string State { get; set; } = "pending";
    public string? AcceptedBy { get; set; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
