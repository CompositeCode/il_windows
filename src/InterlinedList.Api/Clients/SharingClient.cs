using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Sharing for <c>lists</c>, <c>documents</c>, <c>list-folders</c> and <c>doc-folders</c>
/// (spec §7.9, §8.7, §11): grants, share links, email invites, watching, and opening links.
/// </summary>
public sealed class SharingClient(ApiClient api)
{
    public static readonly IReadOnlyList<string> ResourceTypes = ["lists", "documents", "list-folders", "doc-folders"];
    public static readonly IReadOnlyList<string> GrantRoles = ["viewer", "commenter", "editor", "manager"];
    public static readonly IReadOnlyList<string> LinkRoles = ["viewer", "commenter", "editor"];
    public static readonly IReadOnlyList<string> LinkExpiries = ["never", "1d", "7d", "30d"];
    public const int MinPasswordLength = 4;

    /// <summary>Rank of a role, for "up to my own role" checks (owner highest).</summary>
    public static int RoleRank(string? role) => role switch
    {
        "viewer" => 1,
        "commenter" => 2,
        "editor" => 3,
        "manager" => 4,
        "owner" => 5,
        _ => 0,
    };

    public Task<AccessSummary> GetAccessAsync(string type, string id, CancellationToken ct = default) =>
        api.GetAsync<AccessSummary>(Path(type, id, "access"), null, ct);

    /// <summary>Grants a person (by handle) a role.</summary>
    public Task<ShareGrant> GrantToHandleAsync(string type, string id, string handle, string role, bool notifyEmail = true, CancellationToken ct = default) =>
        api.PostAsync<ShareGrant>(Path(type, id, "grants"), new
        {
            principal_type = "user",
            handle = handle.Trim().TrimStart('@'),
            role,
            notify_email = notifyEmail,
        }, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    public Task<ShareGrant> ChangeGrantRoleAsync(string type, string id, string grantId, string role, CancellationToken ct = default) =>
        api.PatchAsync<ShareGrant>(Path(type, id, "grants/" + Uri.EscapeDataString(grantId)), new { role }, null, ct);

    public Task RevokeGrantAsync(string type, string id, string grantId, CancellationToken ct = default) =>
        api.DeleteAsync(Path(type, id, "grants/" + Uri.EscapeDataString(grantId)), null, ct);

    /// <summary>Creates a share link. The response's <c>url</c> and <c>token</c> are shown only once.</summary>
    public Task<ShareLink> CreateLinkAsync(string type, string id, string role, string expires = "never", string? password = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["role"] = role, ["expires_at"] = expires };
        if (!string.IsNullOrEmpty(password)) body["password"] = password;
        return api.PostAsync<ShareLink>(Path(type, id, "links"), body, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);
    }

    public Task RevokeLinkAsync(string type, string id, string linkId, CancellationToken ct = default) =>
        api.DeleteAsync(Path(type, id, "links/" + Uri.EscapeDataString(linkId)), null, ct);

    public Task<ShareInvite> InviteByEmailAsync(string type, string id, string email, string role, CancellationToken ct = default) =>
        api.PostAsync<ShareInvite>(Path(type, id, "invites"), new { email = email.Trim(), role },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    public Task RevokeInviteAsync(string type, string id, string inviteId, CancellationToken ct = default) =>
        api.DeleteAsync(Path(type, id, "invites/" + Uri.EscapeDataString(inviteId)), null, ct);

    /// <summary>Watches; <paramref name="mode"/> is <c>digest</c> or <c>immediate</c>.</summary>
    public Task<WatchState> WatchAsync(string type, string id, string mode = "digest", CancellationToken ct = default) =>
        api.PutAsync<WatchState>(Path(type, id, "watch"), new { mode }, null, ct);

    public Task UnwatchAsync(string type, string id, CancellationToken ct = default) =>
        api.DeleteAsync(Path(type, id, "watch"), null, ct);

    /// <summary>
    /// Whether I watch a list or document, read from the resource (<c>watching</c>); null for
    /// folders or when it can't be read. The access summary doesn't carry it.
    /// </summary>
    public async Task<bool?> TryGetWatchingAsync(string type, string id, CancellationToken ct = default)
    {
        if (type is not ("lists" or "documents")) return null;
        try
        {
            var resource = await api.GetAsync<JsonElement>($"/v1/{type}/{Uri.EscapeDataString(id)}", null, ct).ConfigureAwait(false);
            return resource.ValueKind == JsonValueKind.Object && resource.TryGetProperty("watching", out var w) &&
                   w.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? w.GetBoolean()
                : null;
        }
        catch (Core.Errors.ApiException)
        {
            return null;
        }
    }

    // ── Opening links and invites ──

    /// <summary>What a share link opens. 401 <c>password_required</c> / 403 <c>password_invalid</c> for protected links.</summary>
    public Task<SharedLinkResolved> ResolveLinkAsync(string token, string? password = null, CancellationToken ct = default) =>
        api.GetAsync<SharedLinkResolved>($"/v1/shared/{Uri.EscapeDataString(token)}", PasswordOptions(password), ct);

    /// <summary>Turns a link into a permanent grant for me.</summary>
    public Task<SharedLinkClaimed> ClaimLinkAsync(string token, string? password = null, CancellationToken ct = default) =>
        api.PostAsync<SharedLinkClaimed>($"/v1/shared/{Uri.EscapeDataString(token)}/claim", null, PasswordOptions(password), ct);

    public Task<InviteLookup> GetInviteAsync(string token, CancellationToken ct = default) =>
        api.GetAsync<InviteLookup>($"/v1/invites/{Uri.EscapeDataString(token)}", null, ct);

    public Task<InviteAccepted> AcceptInviteAsync(string token, CancellationToken ct = default) =>
        api.PostAsync<InviteAccepted>($"/v1/invites/{Uri.EscapeDataString(token)}/accept", null, null, ct);

    /// <summary>Everything shared with me; <paramref name="type"/> narrows to one resource type.</summary>
    public Task<DataList<SharedWithMeItem>> GetSharedWithMeAsync(string? type = null, CancellationToken ct = default) =>
        api.GetAsync<DataList<SharedWithMeItem>>("/v1/shared-with-me", RequestOptions.WithQuery(("type", type)), ct);

    private static string Path(string type, string id, string rest)
    {
        if (!ResourceTypes.Contains(type)) throw new ArgumentException($"Can't share a '{type}'.", nameof(type));
        return $"/v1/{type}/{Uri.EscapeDataString(id)}/{rest}";
    }

    private static RequestOptions? PasswordOptions(string? password) =>
        string.IsNullOrEmpty(password) ? null : new RequestOptions { Headers = new Dictionary<string, string> { ["X-Share-Password"] = password } };
}
