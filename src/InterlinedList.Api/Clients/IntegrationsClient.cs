using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Connected accounts and native account linking (spec §10.7, §4.4).</summary>
public sealed class IntegrationsClient(ApiClient api)
{
    /// <summary>The <c>NativeLinkProvider</c> values the app can link or reconnect.</summary>
    public static readonly IReadOnlyList<string> LinkProviders = ["github", "linkedin", "mastodon", "bluesky", "twitter"];

    /// <summary>The <c>{provider}</c> for an account's platform: the same name, except <c>x</c> → <c>twitter</c>.</summary>
    public static string ProviderFor(string platform) => platform == "x" ? "twitter" : platform;

    /// <summary>The <c>return_to</c> the server sends the browser back to.</summary>
    public static string ReturnUrlFor(string provider) => $"interlinedlist://oauth/{provider}";

    public async Task<List<Integration>> ListAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<Integration>>("/v1/integrations", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Live provider check. X and Bluesky are queued (202) and answer with the stored account.</summary>
    public Task<Integration> VerifyAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<Integration>($"/v1/integrations/{Uri.EscapeDataString(id)}/verify", new { }, null, ct);

    /// <summary>Makes the account the default for its platform.</summary>
    public Task<Integration> SetDefaultAsync(string id, bool isDefault, CancellationToken ct = default) =>
        api.PatchAsync<Integration>($"/v1/integrations/{Uri.EscapeDataString(id)}", new Dictionary<string, object?> { ["is_default"] = isDefault }, null, ct);

    /// <summary>Sets the label shown as <c>display</c>; null clears it.</summary>
    public Task<Integration> SetLabelAsync(string id, string? label, CancellationToken ct = default) =>
        api.PatchAsync<Integration>($"/v1/integrations/{Uri.EscapeDataString(id)}",
            new Dictionary<string, object?> { ["label"] = string.IsNullOrWhiteSpace(label) ? null : label.Trim() }, null, ct);

    /// <summary>Disconnects the account; its tokens are destroyed.</summary>
    public Task DisconnectAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/integrations/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>
    /// Starts linking (or reconnecting). <paramref name="instance"/> is the Mastodon host;
    /// <paramref name="handle"/> is required for Bluesky (handle, DID or PDS URL).
    /// </summary>
    public Task<IntegrationLinkStart> StartLinkAsync(string provider, string returnTo, string? instance = null, string? handle = null,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["return_to"] = returnTo };
        if (!string.IsNullOrWhiteSpace(instance)) body["instance"] = instance.Trim();
        if (!string.IsNullOrWhiteSpace(handle)) body["handle"] = handle.Trim();
        return api.PostAsync<IntegrationLinkStart>($"/v1/integrations/{Uri.EscapeDataString(provider)}/link/start", body, null, ct);
    }

    /// <summary>Finishes a link with the <c>code</c> and <c>state</c> (and Bluesky's <c>iss</c>) handed to <c>return_to</c>.</summary>
    public Task<Integration> FinishLinkAsync(string provider, string code, string state, string? iss = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["code"] = code, ["state"] = state };
        if (!string.IsNullOrEmpty(iss)) body["iss"] = iss;
        return api.PostAsync<Integration>($"/v1/integrations/{Uri.EscapeDataString(provider)}/link", body, null, ct);
    }

    // ── LinkedIn ──

    public async Task<List<LinkedInTarget>> GetLinkedInTargetsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<LinkedInTarget>>("/v1/integrations/linkedin/targets", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Re-fetches the company pages the LinkedIn accounts administer; returns every target afterwards.</summary>
    public async Task<List<LinkedInTarget>> SyncLinkedInPagesAsync(string? accountId = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        if (accountId is not null) body["account_id"] = accountId;
        return (await api.PostAsync<DataList<LinkedInTarget>>("/v1/integrations/linkedin/sync-pages", body, null, ct).ConfigureAwait(false)).Data;
    }

    /// <summary>Makes exactly these targets the LinkedIn defaults.</summary>
    public async Task<List<string>> SetLinkedInDefaultsAsync(IEnumerable<string> targetIds, CancellationToken ct = default)
    {
        var result = await api.PutAsync<JsonElement>("/v1/integrations/linkedin/defaults", new { target_ids = targetIds.Distinct().Take(20).ToList() }, null, ct)
            .ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("target_ids", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Select(i => i.GetString() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();
    }
}
