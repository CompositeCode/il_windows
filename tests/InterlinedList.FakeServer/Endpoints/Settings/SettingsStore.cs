using InterlinedList.Core.Models;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>Per-user state behind the fake Settings endpoints. Tests seed and inspect it directly.</summary>
public sealed class SettingsStore
{
    /// <summary>The fixed TOTP secret; the matching code is always <see cref="TotpCode"/>.</summary>
    public const string TotpSecret = "JBSWY3DPEHPK3PXP";
    public const string TotpCode = "123456";

    private readonly Dictionary<string, UserSettingsState> _users = new();

    public object Gate { get; } = new();

    /// <summary>
    /// Users whose SubstratalApps platform session has ended: the proxied account endpoints answer
    /// <c>401 platform_session_required</c> while the rest of the API keeps working.
    /// </summary>
    public HashSet<string> PlatformSessionEnded { get; } = new();

    public void EndPlatformSession(FakeUser user) { lock (Gate) PlatformSessionEnded.Add(user.Id); }

    public void RequirePlatformSession(FakeUser user)
    {
        lock (Gate)
            if (PlatformSessionEnded.Contains(user.Id))
                throw new FakeHttpException(401, "platform_session_required", "Sign in again to change account settings.");
    }

    public UserSettingsState For(FakeUser user)
    {
        lock (Gate)
        {
            if (!_users.TryGetValue(user.Id, out var s)) _users[user.Id] = s = new UserSettingsState();
            return s;
        }
    }

    /// <summary>Adds a connected account for tests.</summary>
    public Integration SeedIntegration(FakeUser user, string platform, string handle, string health = "ok", bool isDefault = false,
        string? instanceHost = null)
    {
        var i = new Integration
        {
            Id = FakeIds.New("sa_"),
            Platform = platform,
            Handle = handle,
            Display = handle,
            InstanceHost = instanceHost,
            Health = health,
            IsDefault = isDefault,
            Scopes = ["write"],
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        var s = For(user);
        lock (Gate)
        {
            s.Integrations.Add(i);
            if (platform == "linkedin")
                s.LinkedInTargets.Add(new LinkedInTarget { Id = FakeIds.New("lt_"), AccountId = i.Id, Urn = "urn:li:person:1", Name = handle, Kind = "personal" });
        }
        return i;
    }
}

public sealed class UserSettingsState
{
    // Account
    public string? PendingEmail { get; set; }
    public List<PlatformSession>? Sessions { get; set; }
    public bool TotpEnrollmentStarted { get; set; }
    public List<string> RecoveryCodes { get; } = new();
    public bool OrganizationProvided { get; set; }
    public ErasureRequest? Deletion { get; set; }
    public Dictionary<string, (string ContentType, bool Uploaded)> AvatarUploads { get; } = new();

    // Privacy
    public List<string> Blocks { get; } = new();
    public Dictionary<string, DateTimeOffset?> Mutes { get; } = new();
    public List<MutedWord> MutedWords { get; } = new();
    public List<string> IncomingRequests { get; } = new();
    public List<string> OutgoingRequests { get; } = new();
    public List<string> Followers { get; } = new();

    // Notifications
    public Dictionary<string, AppSettingsNotificationMatrixValue>? Matrix { get; set; }

    // Developer
    public List<ApiToken> Tokens { get; } = new();
    public List<Webhook> Webhooks { get; } = new();
    public Dictionary<string, string> WebhookSecrets { get; } = new();
    public Dictionary<string, List<WebhookDelivery>> Deliveries { get; } = new();

    // Integrations
    public List<Integration> Integrations { get; } = new();
    public Dictionary<string, PendingLink> LinkStates { get; } = new();
    public List<LinkedInTarget> LinkedInTargets { get; } = new();
}

public sealed record PendingLink(string Provider, string ReturnTo, DateTimeOffset ExpiresAt, string? Instance, string? Handle);
