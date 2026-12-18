using System.Text.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>The GitHub integration endpoints GitHub-backed lists use, over fake repositories.</summary>
internal static class GitHubEndpoints
{
    private static readonly string[] Labels = ["bug", "feature", "docs"];
    private static readonly string[] Assignees = ["ada-gh", "grace-gh"];

    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        FakeUser Connected(HttpContext ctx)
        {
            var u = ctx.User(host);
            if (store.GitHubDisconnected.Contains(u.Id)) throw new FakeHttpException(409, "account_not_configured", "Connect GitHub in Settings → Integrations first.");
            return u;
        }

        FakeRepo Repo(string owner, string name) =>
            store.Repos.TryGetValue($"{owner}/{name}", out var r) ? r : throw FakeHttp.NotFound("That repository doesn't exist.");

        app.MapGet("/v1/integrations/github/orgs", (HttpContext ctx) =>
        {
            Connected(ctx);
            return FakeHttp.DataList(store.Repos.Values.Select(r => r.Owner).Distinct().Select(o => new GitHubOrg { Login = o }));
        });

        app.MapGet("/v1/integrations/github/repos", (HttpContext ctx) =>
        {
            Connected(ctx);
            var org = ctx.Request.Query["org"].ToString();
            return FakeHttp.DataList(store.Repos.Values.Where(r => string.IsNullOrEmpty(org) || r.Owner == org)
                .Select(r => new GitHubRepo { Owner = r.Owner, Name = r.Name, FullName = r.FullName, Private = false, HasIssues = true }));
        });

        app.MapGet("/v1/integrations/github/repos/{o}/{r}/labels", (HttpContext ctx, string o, string r) =>
        {
            Connected(ctx);
            Repo(o, r);
            return FakeHttp.DataList(Labels.Select(l => new GitHubLabel { Name = l, Color = l == "bug" ? "d73a4a" : "a2eeef" }));
        });

        app.MapGet("/v1/integrations/github/repos/{o}/{r}/assignees", (HttpContext ctx, string o, string r) =>
        {
            Connected(ctx);
            Repo(o, r);
            return FakeHttp.DataList(Assignees.Select(a => new GitHubUser { Login = a, AvatarUrl = $"https://avatars.example/{a}" }));
        });

        app.MapGet("/v1/integrations/github/repos/{o}/{r}/next-issue-number", (HttpContext ctx, string o, string r) =>
        {
            Connected(ctx);
            var repo = Repo(o, r);
            return FakeHttp.Json(new { next_number = repo.Issues.Select(i => i.Number).DefaultIfEmpty(0).Max() + 1 });
        });

        app.MapGet("/v1/integrations/github/issues", (HttpContext ctx) =>
        {
            Connected(ctx);
            var full = ctx.Request.Query["repo"].ToString();
            var repo = store.Repos.TryGetValue(full, out var rr) ? rr : throw FakeHttp.Validation("repo", "not_found");
            var stateFilter = ctx.Request.Query["state"].ToString();
            return FakeHttp.Page(ctx, repo.Issues.Where(i => string.IsNullOrEmpty(stateFilter) || stateFilter == "all" || i.State == stateFilter));
        });

        app.MapPost("/v1/integrations/github/issues", async (HttpContext ctx) =>
        {
            Connected(ctx);
            var body = await FakeHttp.BodyAsync(ctx);
            var repo = store.Repos.TryGetValue(body.Str("repo") ?? "", out var rr) ? rr : throw FakeHttp.Validation("repo", "not_found");
            var title = body.Str("title") ?? throw FakeHttp.Validation("title", "Required.");
            var issue = NewIssue(repo, title, body.Str("body") ?? "", body.StrList("labels"), body.StrList("assignees"));
            return FakeHttp.Json(issue, 201);
        });

        app.MapPatch("/v1/integrations/github/issues/{o}/{r}/{n}", async (HttpContext ctx, string o, string r, long n) =>
        {
            Connected(ctx);
            var repo = Repo(o, r);
            var issue = repo.Issues.FirstOrDefault(i => i.Number == n) ?? throw FakeHttp.NotFound("That issue doesn't exist.");
            var body = await FakeHttp.BodyAsync(ctx);
            if (body.Str("title") is { } t) issue.Title = t;
            if (body.Has("body")) issue.Body = body.Str("body") ?? "";
            if (body.Str("state") is { } s) issue.State = s;
            if (body.Has("labels")) issue.Labels = body.StrList("labels");
            if (body.Has("assignees")) issue.Assignees = body.StrList("assignees");
            issue.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
            return FakeHttp.Json(issue);
        });

        app.MapPost("/v1/integrations/github/issues/{o}/{r}/{n}/comments", async (HttpContext ctx, string o, string r, long n) =>
        {
            var u = Connected(ctx);
            var repo = Repo(o, r);
            if (repo.Issues.All(i => i.Number != n)) throw FakeHttp.NotFound("That issue doesn't exist.");
            var body = (await FakeHttp.BodyAsync(ctx)).Str("body") ?? throw FakeHttp.Validation("body", "Required.");
            var comment = new GitHubComment { Id = repo.Comments.Count + 1, Body = body, User = u.Handle, Url = $"https://github.com/{repo.FullName}/issues/{n}#c{repo.Comments.Count + 1}", CreatedAt = DateTimeOffset.UtcNow.ToString("O") };
            repo.Comments.Add(comment);
            return FakeHttp.Json(comment, 201);
        });
    }

    /// <summary>The fixed schema of a GitHub-backed list.</summary>
    public static List<Field> IssueFields() =>
    [
        new() { Key = "number", Label = "Number", Type = FieldTypes.Number, DisplayOrder = 0, Validation = new FieldValidation { Integer = true } },
        new() { Key = "title", Label = "Title", Type = FieldTypes.Text, Required = true, DisplayOrder = 1 },
        new() { Key = "body", Label = "Body", Type = FieldTypes.Markdown, DisplayOrder = 2 },
        new() { Key = "state", Label = "State", Type = FieldTypes.Select, DisplayOrder = 3, Options = [new() { Value = "open", Label = "Open", Color = "#16A34A" }, new() { Value = "closed", Label = "Closed", Color = "#7C3AED" }] },
        new() { Key = "labels", Label = "Labels", Type = FieldTypes.Multiselect, DisplayOrder = 4, Options = Labels.Select(l => new FieldOption { Value = l, Label = l }).ToList() },
        new() { Key = "assignees", Label = "Assignees", Type = FieldTypes.Multiselect, DisplayOrder = 5, Options = Assignees.Select(a => new FieldOption { Value = a, Label = a }).ToList() },
        new() { Key = "url", Label = "URL", Type = FieldTypes.Url, DisplayOrder = 6 },
        new() { Key = "created_at", Label = "Created", Type = FieldTypes.DateTime, DisplayOrder = 7 },
        new() { Key = "updated_at", Label = "Updated", Type = FieldTypes.DateTime, DisplayOrder = 8 },
    ];

    private static GitHubIssue NewIssue(FakeRepo repo, string title, string body, List<string> labels, List<string> assignees)
    {
        var number = repo.Issues.Select(i => i.Number).DefaultIfEmpty(0).Max() + 1;
        var now = DateTimeOffset.UtcNow.ToString("O");
        var issue = new GitHubIssue
        {
            Number = number, Title = title, Body = body, State = "open", Labels = labels, Assignees = assignees,
            Url = $"https://github.com/{repo.FullName}/issues/{number}", CreatedAt = now, UpdatedAt = now,
        };
        repo.Issues.Add(issue);
        return issue;
    }

    private static Dictionary<string, JsonElement> DataOf(GitHubIssue i)
    {
        var data = new Dictionary<string, JsonElement>
        {
            ["number"] = JsonValues.From(i.Number),
            ["title"] = JsonValues.From(i.Title),
            ["state"] = JsonValues.From(i.State),
            ["url"] = JsonValues.From(i.Url),
            ["created_at"] = JsonValues.From(FieldValues.FormatDateTime(DateTimeOffset.Parse(i.CreatedAt))),
            ["updated_at"] = JsonValues.From(FieldValues.FormatDateTime(DateTimeOffset.Parse(i.UpdatedAt))),
        };
        if (i.Body.Length > 0) data["body"] = JsonValues.From(i.Body);
        if (i.Labels.Count > 0) data["labels"] = JsonValues.From(i.Labels.Where(Labels.Contains).ToList());
        if (i.Assignees.Count > 0) data["assignees"] = JsonValues.From(i.Assignees.Where(Assignees.Contains).ToList());
        return data;
    }

    /// <summary>Mirrors the repository's issues into the list; returns what changed.</summary>
    public static (int Created, int Updated, int Deleted) SyncFromRepo(ListsStore store, FakeList list, FakeUser actor)
    {
        if (list.GitHubRepo is null || !store.Repos.TryGetValue(list.GitHubRepo, out var repo)) return (0, 0, 0);
        int created = 0, updated = 0, deleted = 0;
        lock (store.Gate)
        {
            foreach (var issue in repo.Issues.OrderBy(i => i.Number))
            {
                var data = DataOf(issue);
                var row = list.Rows.FirstOrDefault(r => r.ExternalRef == issue.Number.ToString());
                if (row is null)
                {
                    row = store.AddRow(list, actor, data);
                    row.ExternalRef = issue.Number.ToString();
                    created++;
                }
                else if (!data.All(kv => row.Data.TryGetValue(kv.Key, out var v) && JsonValues.Same(v, kv.Value)) || data.Count != row.Data.Count)
                {
                    var before = new Dictionary<string, JsonElement>(row.Data);
                    row.Data = data;
                    row.Version++;
                    row.UpdatedAt = DateTimeOffset.UtcNow;
                    store.Record(row, actor, "update", before, data);
                    updated++;
                }
            }
            foreach (var row in list.LiveRows.Where(r => r.ExternalRef is { } n && repo.Issues.All(i => i.Number.ToString() != n)).ToList())
            {
                row.Deleted = true;
                row.Version++;
                deleted++;
            }
        }
        return (created, updated, deleted);
    }

    public static void CreateIssueForRow(ListsStore store, FakeList list, FakeRow row)
    {
        if (list.GitHubRepo is null || !store.Repos.TryGetValue(list.GitHubRepo, out var repo)) return;
        var issue = NewIssue(repo, Str(row, "title") ?? "Untitled", Str(row, "body") ?? "", List(row, "labels"), List(row, "assignees"));
        row.ExternalRef = issue.Number.ToString();
        foreach (var (k, v) in DataOf(issue)) row.Data[k] = v;
    }

    public static void UpdateIssueFromRow(ListsStore store, FakeList list, FakeRow row)
    {
        var issue = IssueOf(store, list, row);
        if (issue is null) return;
        issue.Title = Str(row, "title") ?? issue.Title;
        issue.Body = Str(row, "body") ?? "";
        issue.State = Str(row, "state") ?? issue.State;
        issue.Labels = List(row, "labels");
        issue.Assignees = List(row, "assignees");
        issue.UpdatedAt = DateTimeOffset.UtcNow.ToString("O");
    }

    public static void SetIssueState(ListsStore store, FakeList list, FakeRow row, string state)
    {
        if (IssueOf(store, list, row) is { } issue)
        {
            issue.State = state;
            row.Data["state"] = JsonValues.From(state);
        }
    }

    private static GitHubIssue? IssueOf(ListsStore store, FakeList list, FakeRow row) =>
        list.GitHubRepo is not null && store.Repos.TryGetValue(list.GitHubRepo, out var repo)
            ? repo.Issues.FirstOrDefault(i => i.Number.ToString() == row.ExternalRef)
            : null;

    private static string? Str(FakeRow row, string key) =>
        row.Data.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<string> List(FakeRow row, string key) =>
        row.Data.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
}
