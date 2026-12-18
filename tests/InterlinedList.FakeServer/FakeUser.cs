namespace InterlinedList.FakeServer;

public sealed class FakeUser
{
    public required string Id { get; init; }
    public required string Usr { get; init; }
    public required string Email { get; set; }
    public required string Password { get; set; }
    public string? Handle { get; set; }
    public string DisplayName { get; set; } = "";
    public string? Bio { get; set; }
    public string? Pronouns { get; set; }
    public string? Location { get; set; }
    public List<(string Url, string? Label)> Links { get; } = new();
    public List<(string Type, string Id)> Pinned { get; } = new();
    public bool EmailVerified { get; set; } = true;
    public string? MfaCode { get; set; }
    public string Plan { get; set; } = "free";
    public string Standing { get; set; } = "active";
    public bool IsPrivate { get; set; }
    public string? AvatarUrl { get; set; }
    public string? HeaderUrl { get; set; }
    public DateTimeOffset? HandleChangedAt { get; set; }
    public Dictionary<string, object?> AppSettings { get; } = new();
    public Dictionary<string, object?> GlobalSettings { get; } = new() { ["locale"] = "en-US", ["timezone"] = "America/Denver", ["theme"] = "system" };
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>Until when a step-up (reauthenticate) is valid.</summary>
    public DateTimeOffset? SteppedUpUntil { get; set; }
}

public sealed class FakeToken
{
    public required string Access { get; init; }
    public required string Refresh { get; init; }
    public required string UserId { get; init; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Revoked { get; set; }
    public bool RefreshUsed { get; set; }
}
