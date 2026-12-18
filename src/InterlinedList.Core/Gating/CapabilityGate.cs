using System.Reflection;
using System.Text.Json.Serialization;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Gating;

/// <summary>Action keys in <c>Capabilities.can</c> / <c>denials</c> (the API reference lists every key).</summary>
public static class Actions
{
    public const string PostMessage = "post_message";
    public const string Reply = "reply";
    public const string Push = "push";
    public const string Dig = "dig";
    public const string Bookmark = "bookmark";
    public const string Follow = "follow";
    public const string BlockMute = "block_mute";
    public const string Report = "report";
    public const string SendDm = "send_dm";
    public const string UploadMedia = "upload_media";
    public const string EditProfile = "edit_profile";
    public const string CreateList = "create_list";
    public const string EditList = "edit_list";
    public const string CreateDocument = "create_document";
    public const string EditDocument = "edit_document";
    public const string Comment = "comment";
    public const string Share = "share";
    public const string PublishBlog = "publish_blog";
    public const string Syndicate = "syndicate";
    public const string UseAi = "use_ai";
    public const string ExportData = "export_data";
    public const string ManageTokens = "manage_tokens";
    public const string ManageWebhooks = "manage_webhooks";
}

/// <summary>A decision for one action: allowed, or denied with a reason code and an explanation.</summary>
public sealed record Gate(bool Allowed, string? Reason, string? Explanation)
{
    public static readonly Gate Open = new(true, null, null);
}

/// <summary>
/// Answers "may the person do X, and if not, why?" from <c>GET /v1/me/capabilities</c>.
/// Never hard-codes plan rules: an unknown action is allowed unless the server denies it.
/// </summary>
public sealed class CapabilityGate
{
    private readonly Dictionary<string, bool> _can = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _denials = new(StringComparer.Ordinal);

    public CapabilityGate(Capabilities? capabilities = null)
    {
        if (capabilities is null) return;
        Capabilities = capabilities;
        Read(capabilities.Can, _can);
        Read(capabilities.Denials, _denials);
    }

    public Capabilities? Capabilities { get; }

    public bool IsFreePlan => Capabilities?.Plan == "free";
    public bool EmailVerified => Capabilities?.EmailVerified ?? true;
    public string Standing => Capabilities?.Standing ?? "active";

    public Gate Check(string action)
    {
        if (Capabilities is null) return Gate.Open;
        if (_can.TryGetValue(action, out var allowed) && allowed) return Gate.Open;
        var reason = _denials.GetValueOrDefault(action);
        if (!_can.ContainsKey(action) && reason is null) return Gate.Open;
        return new Gate(false, reason, Explain(reason));
    }

    public bool Can(string action) => Check(action).Allowed;

    public static string Explain(string? reason) => reason switch
    {
        "email_unverified" => "Verify your email address to do this.",
        "plan_required" => "This needs InterlinedList Standard.",
        "limit_reached" => "You've reached your Free plan limit. Upgrade to Standard to create more.",
        "subscription_required" => "Your access to InterlinedList has ended.",
        "standing_restricted" => "Your account is restricted to reading.",
        "standing_suspended" => "Your account is suspended.",
        "rate_limited" => "You're doing that too often. Try again shortly.",
        "scope_missing" => "This sign-in can't do that.",
        _ => "You can't do this right now.",
    };

    private static void Read<T>(object? source, Dictionary<string, T> target)
    {
        if (source is null) return;
        foreach (var p in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
            if (name is null) continue;
            if (p.GetValue(source) is T value) target[name] = value;
        }
        if (source.GetType().GetProperty("ExtensionData")?.GetValue(source) is Dictionary<string, System.Text.Json.JsonElement> extra)
        {
            foreach (var (k, v) in extra)
            {
                object? value = v.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.True => true,
                    System.Text.Json.JsonValueKind.False => false,
                    System.Text.Json.JsonValueKind.String => v.GetString(),
                    _ => null,
                };
                if (value is T t) target[k] = t;
            }
        }
    }
}
