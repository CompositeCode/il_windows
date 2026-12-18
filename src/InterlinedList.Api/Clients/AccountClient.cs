using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>The signed-in person: profile, capabilities, plan, limits, settings, AI status.</summary>
public sealed class AccountClient(ApiClient api)
{
    public Task<Me> GetMeAsync(CancellationToken ct = default) => api.GetAsync<Me>("/v1/me", null, ct);

    public Task<Capabilities> GetCapabilitiesAsync(CancellationToken ct = default) =>
        api.GetAsync<Capabilities>("/v1/me/capabilities", null, ct);

    public Task<PlanStatus> GetPlanAsync(CancellationToken ct = default) => api.GetAsync<PlanStatus>("/v1/me/plan", null, ct);

    public Task<PublicLimits> GetLimitsAsync(CancellationToken ct = default) =>
        api.GetAsync<PublicLimits>("/v1/limits", new RequestOptions { Anonymous = true }, ct);

    public Task<AiStatus> GetAiStatusAsync(CancellationToken ct = default) => api.GetAsync<AiStatus>("/v1/ai/status", null, ct);

    public Task<Settings> GetSettingsAsync(CancellationToken ct = default) => api.GetAsync<Settings>("/v1/me/settings", null, ct);

    /// <summary>Writes any subset of settings keys. Values that are null are sent as explicit nulls.</summary>
    public Task<Settings> PatchSettingsAsync(IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<Settings>("/v1/me/settings", changes, null, ct);

    public Task<Me> PatchProfileAsync(IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<Me>("/v1/me/profile", changes, null, ct);

    public Task<HandleAvailability> CheckHandleAsync(string handle, CancellationToken ct = default) =>
        api.GetAsync<HandleAvailability>($"/v1/handles/{Uri.EscapeDataString(handle)}/availability", null, ct);

    public Task<Me> ChangeHandleAsync(string handle, CancellationToken ct = default) =>
        api.PutAsync<Me>("/v1/me/handle", new { handle }, null, ct);

    public Task<RealtimeTicket> GetRealtimeTicketAsync(IEnumerable<string> channels, CancellationToken ct = default) =>
        api.PostAsync<RealtimeTicket>("/v1/realtime/ticket", new { channels = channels.Distinct().Take(50).ToList() }, null, ct);

    public Task<JsonElement> GetRecentAsync(CancellationToken ct = default) => api.GetAsync<JsonElement>("/v1/me/recent", null, ct);
}
