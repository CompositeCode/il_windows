using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

public sealed class GitHubNextIssueNumber
{
    [JsonPropertyName("next_number")] public long NextNumber { get; set; }
}

/// <summary>
/// GitHub integration endpoints used by GitHub-backed lists (spec §8.8): repository pickers,
/// labels/assignees and issue edits. Needs GitHub connected (<c>409 account_not_configured</c>).
/// </summary>
public sealed class GitHubClient(ApiClient api)
{
    public async Task<List<GitHubOrg>> GetOrgsAsync(CancellationToken ct = default) =>
        (await api.GetAsync<DataList<GitHubOrg>>("/v1/integrations/github/orgs", null, ct).ConfigureAwait(false)).Data;

    /// <summary>Repositories of an organisation, or mine when <paramref name="org"/> is null.</summary>
    public async Task<List<GitHubRepo>> GetReposAsync(string? org = null, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<GitHubRepo>>("/v1/integrations/github/repos", RequestOptions.WithQuery(("org", org)), ct).ConfigureAwait(false)).Data;

    public async Task<List<GitHubLabel>> GetLabelsAsync(string owner, string repo, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<GitHubLabel>>($"/v1/integrations/github/repos/{owner}/{repo}/labels", null, ct).ConfigureAwait(false)).Data;

    public async Task<List<GitHubUser>> GetAssigneesAsync(string owner, string repo, CancellationToken ct = default) =>
        (await api.GetAsync<DataList<GitHubUser>>($"/v1/integrations/github/repos/{owner}/{repo}/assignees", null, ct).ConfigureAwait(false)).Data;

    public async Task<long> GetNextIssueNumberAsync(string owner, string repo, CancellationToken ct = default) =>
        (await api.GetAsync<GitHubNextIssueNumber>($"/v1/integrations/github/repos/{owner}/{repo}/next-issue-number", null, ct).ConfigureAwait(false)).NextNumber;

    /// <summary>Issues of <c>owner/repo</c>; <paramref name="state"/> is open, closed or all. The cursor is GitHub's page number.</summary>
    public Task<Page<GitHubIssue>> GetIssuesAsync(string repo, string? state = null, PageRequest? page = null, CancellationToken ct = default) =>
        api.GetPageAsync<GitHubIssue>("/v1/integrations/github/issues", page, RequestOptions.WithQuery(("repo", repo), ("state", state)), ct);

    public Task<GitHubIssue> CreateIssueAsync(string repo, string title, string? body, IReadOnlyList<string>? labels = null,
        IReadOnlyList<string>? assignees = null, CancellationToken ct = default) =>
        api.PostAsync<GitHubIssue>("/v1/integrations/github/issues", new { repo, title, body, labels, assignees },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>Edits title, body, state (open/closed), labels or assignees (only the keys given).</summary>
    public Task<GitHubIssue> UpdateIssueAsync(string owner, string repo, long number, IReadOnlyDictionary<string, object?> changes, CancellationToken ct = default) =>
        api.PatchAsync<GitHubIssue>($"/v1/integrations/github/issues/{owner}/{repo}/{number}", changes, null, ct);

    public Task<GitHubComment> CommentAsync(string owner, string repo, long number, string body, CancellationToken ct = default) =>
        api.PostAsync<GitHubComment>($"/v1/integrations/github/issues/{owner}/{repo}/{number}/comments", new { body },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);
}
