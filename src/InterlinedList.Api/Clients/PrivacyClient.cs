using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>Settings → Privacy &amp; Safety: blocks, mutes, muted words and follow requests (spec §10.6).</summary>
public sealed class PrivacyClient(ApiClient api)
{
    // ── Blocks ──

    public Task<Page<Profile>> GetBlocksAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Profile>("/v1/me/blocks", page, null, ct);

    /// <summary>Blocks a person (removes follows both ways). Idempotent.</summary>
    public Task BlockAsync(string userId, CancellationToken ct = default) =>
        api.PutAsync<JsonElement>($"/v1/me/blocks/{Uri.EscapeDataString(userId)}", null, null, ct);

    public Task UnblockAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/blocks/{Uri.EscapeDataString(userId)}", null, ct);

    // ── Mutes ──

    /// <summary>Muted accounts; expired mutes are left out.</summary>
    public Task<Page<MutedProfile>> GetMutesAsync(PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<MutedProfile>("/v1/me/mutes", page, null, ct);

    /// <summary>Mutes a person until <paramref name="until"/> (null: until unmuted). Muting again replaces the expiry.</summary>
    public Task MuteAsync(string userId, DateTimeOffset? until, CancellationToken ct = default) =>
        api.PutAsync<JsonElement>($"/v1/me/mutes/{Uri.EscapeDataString(userId)}",
            new Dictionary<string, object?> { ["until"] = until?.ToUniversalTime().ToString("O") }, null, ct);

    public Task UnmuteAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/mutes/{Uri.EscapeDataString(userId)}", null, ct);

    // ── Muted words ──

    /// <summary>Every muted word, expired ones included.</summary>
    public async Task<List<MutedWord>> GetMutedWordsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<MutedWord>>("/v1/me/muted-words", null, ct).ConfigureAwait(false)).Data;

    public Task<MutedWord> AddMutedWordAsync(string phrase, bool wholeWord, DateTimeOffset? until, CancellationToken ct = default) =>
        api.PostAsync<MutedWord>("/v1/me/muted-words", new Dictionary<string, object?>
        {
            ["phrase"] = phrase.Trim(),
            ["whole_word"] = wholeWord,
            ["until"] = until?.ToUniversalTime().ToString("O"),
        }, null, ct);

    public Task RemoveMutedWordAsync(string id, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/muted-words/{Uri.EscapeDataString(id)}", null, ct);

    // ── Follow requests ──

    public Task<FollowRequestCounts> GetFollowRequestCountsAsync(CancellationToken ct = default) =>
        api.GetAsync<FollowRequestCounts>("/v1/me/follow-requests/count", null, ct);

    /// <summary>Incoming (<c>incoming</c>) or outgoing (<c>outgoing</c>) follow requests.</summary>
    public Task<Page<Profile>> GetFollowRequestsAsync(string direction, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<Profile>("/v1/me/follow-requests", page, RequestOptions.WithQuery(("direction", direction)), ct);

    public Task ApproveFollowRequestAsync(string userId, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>($"/v1/me/follow-requests/{Uri.EscapeDataString(userId)}/approve", null, null, ct);

    public Task RejectFollowRequestAsync(string userId, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>($"/v1/me/follow-requests/{Uri.EscapeDataString(userId)}/reject", null, null, ct);

    public Task RemoveFollowerAsync(string userId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/followers/{Uri.EscapeDataString(userId)}", null, ct);

    /// <summary>Reads every page of a small collection (blocks, mutes, requests are short lists).</summary>
    public async Task<List<T>> AllAsync<T>(Func<PageRequest, Task<Page<T>>> pager, int max = 500, CancellationToken ct = default)
    {
        var result = new List<T>();
        string? cursor = null;
        do
        {
            var page = await pager(new PageRequest(100, cursor)).ConfigureAwait(false);
            result.AddRange(page.Data);
            cursor = page.PageInfo.HasMore ? page.PageInfo.NextCursor : null;
        } while (cursor is not null && result.Count < max && !ct.IsCancellationRequested);
        return result;
    }
}
