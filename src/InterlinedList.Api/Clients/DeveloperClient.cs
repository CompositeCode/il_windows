using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Settings → Developer: personal access tokens, webhooks and usage (spec §10.8).</summary>
public sealed class DeveloperClient(ApiClient api)
{
    /// <summary>Scopes offered when creating a token (the contract also has <c>orgs:read</c>).</summary>
    public static readonly IReadOnlyList<string> TokenScopes =
    [
        "profile:read", "profile:write", "messages:read", "messages:write", "lists:read", "lists:write",
        "documents:read", "documents:write", "dm:read", "dm:write", "notifications:read", "social:read",
        "social:write", "media:write", "exports:run", "webhooks:manage",
    ];

    /// <summary>Every event a webhook can subscribe to (also returned by <c>GET /v1/me/webhooks</c>).</summary>
    public static readonly IReadOnlyList<string> WebhookEvents =
    [
        "message.created", "message.updated", "message.deleted", "mention.created", "follow.created",
        "list.row.created", "list.row.updated", "list.row.deleted", "list.updated", "document.updated",
        "document.published", "share.granted", "syndication.failed", "export.ready",
    ];

    // ── Tokens ──

    /// <summary>All tokens, revoked and expired included, newest first.</summary>
    public async Task<List<ApiToken>> ListTokensAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<ApiToken>>("/v1/me/tokens", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Creates a token (step-up). The <c>token</c> value is returned only this once.</summary>
    public Task<ApiTokenCreated> CreateTokenAsync(string name, IEnumerable<string> scopes, int? expiresInDays, CancellationToken ct = default) =>
        api.PostAsync<ApiTokenCreated>("/v1/me/tokens", new Dictionary<string, object?>
        {
            ["name"] = name.Trim(),
            ["scopes"] = scopes.Distinct().ToList(),
            ["expires_in_days"] = expiresInDays,
        }, null, ct);

    public Task RevokeTokenAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/tokens/{Uri.EscapeDataString(id)}", null, ct);

    // ── Webhooks ──

    public Task<WebhookList> ListWebhooksAsync(CancellationToken ct = default) =>
        api.GetAsync<WebhookList>("/v1/me/webhooks", null, ct);

    /// <summary>Adds a webhook (step-up). The signing <c>secret</c> is returned only this once.</summary>
    public Task<WebhookCreated> CreateWebhookAsync(string url, IEnumerable<string> events, CancellationToken ct = default) =>
        api.PostAsync<WebhookCreated>("/v1/me/webhooks", new { url = url.Trim(), events = events.Distinct().ToList() }, null, ct);

    /// <summary>Updates URL, events and/or status (<c>active</c> resets the failure count, <c>paused</c>).</summary>
    public Task<Webhook> UpdateWebhookAsync(string id, string? url = null, IEnumerable<string>? events = null, string? status = null,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        if (url is not null) body["url"] = url.Trim();
        if (events is not null) body["events"] = events.Distinct().ToList();
        if (status is not null) body["status"] = status;
        return api.PatchAsync<Webhook>($"/v1/me/webhooks/{Uri.EscapeDataString(id)}", body, null, ct);
    }

    public Task DeleteWebhookAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/webhooks/{Uri.EscapeDataString(id)}", null, ct);

    public Task SendTestAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>($"/v1/me/webhooks/{Uri.EscapeDataString(id)}/test", new { }, null, ct);

    /// <summary>Rotates the signing secret; the old one stops working at once. The new one is shown once.</summary>
    public Task<WebhookSecret> RotateSecretAsync(string id, CancellationToken ct = default) =>
        api.PostAsync<WebhookSecret>($"/v1/me/webhooks/{Uri.EscapeDataString(id)}/rotate-secret", new { }, null, ct);

    /// <summary>The 100 most recent delivery attempts (30 days), newest first.</summary>
    public async Task<List<WebhookDelivery>> ListDeliveriesAsync(string id, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<WebhookDelivery>>($"/v1/me/webhooks/{Uri.EscapeDataString(id)}/deliveries", null, ct).ConfigureAwait(false)).Data;

    public Task RedeliverAsync(string webhookId, string deliveryId, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>($"/v1/me/webhooks/{Uri.EscapeDataString(webhookId)}/deliveries/{Uri.EscapeDataString(deliveryId)}/redeliver",
            new { }, null, ct);

    // ── Usage ──

    /// <summary>API, AI and storage use; <paramref name="groupBy"/> is <c>token</c> or <c>route</c>. Defaults to 30 days.</summary>
    public Task<Usage> GetUsageAsync(string groupBy = "token", DateTimeOffset? since = null, DateTimeOffset? until = null,
        CancellationToken ct = default) =>
        api.GetAsync<Usage>("/v1/me/usage", RequestOptions.WithQuery(
            ("group_by", groupBy),
            ("since", since?.ToUniversalTime().ToString("O")),
            ("until", until?.ToUniversalTime().ToString("O"))), ct);

    /// <summary><c>{data, events}</c> from <c>GET /v1/me/webhooks</c>.</summary>
    public sealed class WebhookList
    {
        [JsonPropertyName("data")]
        public List<Webhook> Data { get; set; } = new();

        [JsonPropertyName("events")]
        public List<string> Events { get; set; } = new();
    }
}
