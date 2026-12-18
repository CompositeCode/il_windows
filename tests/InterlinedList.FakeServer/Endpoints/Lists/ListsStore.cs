using System.Globalization;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>Everything the fake Lists API knows. Tests read and change it through <c>State.Store&lt;ListsStore&gt;()</c>.</summary>
public sealed class ListsStore
{
    public object Gate { get; } = new();
    public Dictionary<string, FakeList> Lists { get; } = new();
    public Dictionary<string, FakeFolder> Folders { get; } = new();
    public List<ListConnection> Connections { get; } = new();
    public List<ListTemplate> Templates { get; } = new();
    public Dictionary<string, FakeGeneration> Generations { get; } = new();
    public Dictionary<string, FakeRepo> Repos { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Uploaded file bytes by media id (captured from the fake S3 upload).</summary>
    public Dictionary<string, byte[]> Uploads { get; } = new();

    /// <summary>Lists with more rows than this export as a job (202) instead of inline.</summary>
    public int InlineExportLimit { get; set; } = 1000;
    /// <summary>Makes the next GitHub sync fail with this reason.</summary>
    public string? NextSyncFailure { get; set; }
    /// <summary>Delay before AI output streams.</summary>
    public TimeSpan AiDelay { get; set; } = TimeSpan.FromMilliseconds(40);
    /// <summary>Don't publish <c>ai.done</c> (simulates a missed event; the result is still readable over REST).</summary>
    public bool DropAiDone { get; set; }
    /// <summary>Users who haven't connected GitHub.</summary>
    public HashSet<string> GitHubDisconnected { get; } = new();

    // Create from… sources that live in other features' stores. Tests (or the composed fake) fill these.
    public Dictionary<string, FakeMessageSource> Messages { get; } = new();
    public Dictionary<string, (string OwnerId, string Title, string Markdown)> Documents { get; } = new();
    public List<(string OwnerId, string Text)> Drafts { get; } = new();
    public Dictionary<string, (string OwnerId, List<string> ListIds, List<string> DocumentIds, List<string> DraftIds)> MaterializeOps { get; } = new();

    /// <summary>Overrides for other stores, when the composed fake server wires them.</summary>
    public Func<FakeUser, string, FakeMessageSource?>? MessageLookup { get; set; }
    public Func<FakeUser, string, (string Title, string Markdown)?>? DocumentLookup { get; set; }
    public Func<FakeUser, string, string, string>? CreateDocument { get; set; }
    public Func<FakeUser, string, string>? CreateDraft { get; set; }

    public ListsStore()
    {
        SeedTemplates();
        SeedRepos();
    }

    // ── Access ──

    public static readonly string[] Roles = ["viewer", "commenter", "editor", "manager", "owner"];

    public static int Rank(string? role) => role is null ? 0 : Array.IndexOf(Roles, role) + 1;

    public string? RoleOf(FakeList list, FakeUser user)
    {
        if (list.OwnerId == user.Id) return "owner";
        if (list.Grants.TryGetValue(user.Id, out var role)) return role;
        if (list.Visibility is "public" or "link") return "viewer";
        return null;
    }

    /// <summary>Gives someone a role on a list (what the Share dialog's grant would do).</summary>
    public void Grant(string listId, string userId, string role)
    {
        lock (Gate) Lists[listId].Grants[userId] = role;
    }

    public FakeList Get(string listId, FakeUser user, string minRole = "viewer", bool allowDeleted = false)
    {
        FakeList? list;
        lock (Gate) Lists.TryGetValue(listId, out list);
        if (list is null || (list.DeletedAt is not null && !allowDeleted)) throw FakeHttp.NotFound("That list doesn't exist.");
        var role = RoleOf(list, user);
        if (role is null) throw FakeHttp.NotFound("That list doesn't exist.");
        if (Rank(role) < Rank(minRole))
            throw new FakeHttpException(403, "forbidden", minRole switch
            {
                "manager" or "owner" => "Only the list's managers can do this.",
                "editor" => "You can view this list but not edit it.",
                _ => "You can't do this on this list.",
            });
        return list;
    }

    public long OwnedCount(FakeUser user)
    {
        lock (Gate) return Lists.Values.Count(l => l.OwnerId == user.Id && l.DeletedAt is null);
    }

    /// <summary>Free accounts keep one list (403 limit_reached with details.limit/used).</summary>
    public void CheckListLimit(FakeUser user, int adding = 1)
    {
        if (user.Plan != "free") return;
        var used = OwnedCount(user);
        if (used + adding > 1)
            throw new FakeHttpException(403, "limit_reached", $"Free plan: {used} of 1 lists used. Upgrade to Standard to create more.",
                new { limit = 1, used, reason = "limit_reached", upgrade_url = "https://interlinedlist.com/upgrade" });
    }

    // ── Building lists ──

    public FakeList NewList(FakeUser owner, string title)
    {
        var list = new FakeList
        {
            Id = FakeIds.New("l_"),
            OwnerId = owner.Id,
            OwnerHandle = owner.Handle ?? "",
            Title = title,
        };
        list.Slug = Slugify(title) + "-" + list.Id[^4..].ToLowerInvariant();
        list.Views.Add(new View
        {
            Id = FakeIds.New("lv_"),
            ListId = list.Id,
            Scope = "shared",
            Name = "Grid",
            Kind = "table",
            Config = new ViewConfig(),
            IsDefault = true,
            Position = 0,
        });
        lock (Gate) Lists[list.Id] = list;
        return list;
    }

    private static string Slugify(string title)
    {
        var key = FieldKeys.Derive(title).Replace('_', '-');
        return key.Length > 40 ? key[..40].TrimEnd('-') : key;
    }

    public List ToModel(FakeList l, FakeUser viewer, string? expand = null)
    {
        var parts = (expand ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var owner = l.OwnerId == viewer.Id ? viewer : null;
        var model = new List
        {
            Id = l.Id,
            OwnerId = l.OwnerId,
            FolderId = l.OwnerId == viewer.Id ? l.FolderId : null,
            ParentListId = l.ParentListId,
            Slug = l.Slug,
            Title = l.Title,
            Description = l.Description,
            Visibility = l.Visibility,
            Source = l.Source,
            Github = l.GitHubRepo is null ? null : new ListGithub { Repo = l.GitHubRepo, RepoPrivate = false },
            SchemaVersion = l.SchemaVersion,
            Collaborative = l.Collaborative,
            SearchableRows = l.SearchableRows,
            RowCount = l.Rows.Count(r => !r.Deleted),
            MyRole = RoleOf(l, viewer),
            Route = l.Visibility == "public" ? $"/@{l.OwnerHandle}/lists/{l.Slug}" : $"/lists/{l.Id}",
            CreatedAt = l.CreatedAt,
            UpdatedAt = l.UpdatedAt,
            CreatedFrom = l.CreatedFrom,
            DeletedAt = l.DeletedAt?.ToString("O"),
        };
        if (parts.Contains("fields")) model.Fields = ActiveFields(l);
        if (parts.Contains("views")) model.Views = VisibleViews(l, viewer);
        if (parts.Contains("watching")) model.Watching = l.Watchers.ContainsKey(viewer.Id);
        if (parts.Contains("breadcrumbs")) model.Breadcrumbs = Breadcrumbs(l, viewer);
        if (parts.Contains("owner")) model.Owner = new UserMini { Id = l.OwnerId, Handle = l.OwnerHandle, DisplayName = owner?.DisplayName ?? l.OwnerHandle };
        return model;
    }

    public static List<Field> ActiveFields(FakeList l) =>
        l.Fields.Where(f => f.ArchivedAt is null).OrderBy(f => f.DisplayOrder).Select(Clone).ToList();

    public static List<View> VisibleViews(FakeList l, FakeUser viewer) =>
        l.Views.Where(v => v.Scope == "shared" || v.OwnerId == viewer.Id).OrderBy(v => v.Position).ToList();

    private List<ListBreadcrumbsItem> Breadcrumbs(FakeList l, FakeUser viewer)
    {
        var crumbs = new List<ListBreadcrumbsItem>();
        var seen = new HashSet<string>();
        var parentId = l.ParentListId;
        lock (Gate)
        {
            while (parentId is not null && seen.Add(parentId) && Lists.TryGetValue(parentId, out var parent))
            {
                if (parent.DeletedAt is null && RoleOf(parent, viewer) is not null)
                    crumbs.Insert(0, new ListBreadcrumbsItem { Id = parent.Id, Title = parent.Title });
                parentId = parent.ParentListId;
            }
        }
        return crumbs;
    }

    public static Field Clone(Field f) => IlJson.Deserialize<Field>(IlJson.Serialize(f))!;

    public static ListRow ToModel(FakeList l, FakeRow r) => new()
    {
        Id = r.Id,
        ListId = l.Id,
        Data = new Dictionary<string, JsonElement>(r.Data),
        Position = r.Position,
        Version = r.Version,
        ExternalRef = r.ExternalRef,
        CreatedBy = r.CreatedBy,
        UpdatedBy = r.UpdatedBy,
        CreatedAt = r.CreatedAt,
        UpdatedAt = r.UpdatedAt,
    };

    /// <summary>Adds a row at the end, recording history.</summary>
    public FakeRow AddRow(FakeList l, FakeUser actor, Dictionary<string, JsonElement> data)
    {
        var last = l.Rows.Where(r => !r.Deleted).Select(r => r.Position).DefaultIfEmpty(null).Max(StringComparer.Ordinal);
        var row = new FakeRow
        {
            Id = FakeIds.New("r_"),
            Data = data,
            Position = FractionalIndex.After(last),
            Version = 1,
            CreatedBy = actor.Id,
            UpdatedBy = actor.Id,
        };
        l.Rows.Add(row);
        Record(row, actor, "create", null, null);
        l.UpdatedAt = DateTimeOffset.UtcNow;
        return row;
    }

    public void Record(FakeRow row, FakeUser actor, string op, Dictionary<string, JsonElement>? before, Dictionary<string, JsonElement>? after)
    {
        row.History.Insert(0, new RowHistoryEntry
        {
            Id = FakeIds.New("rh_"),
            Version = row.Version,
            Op = op,
            Actor = new RowHistoryEntryActor { Id = actor.Id, Handle = actor.Handle },
            Diff = new RowHistoryEntryDiff { Before = before, After = after, Snapshot = new Dictionary<string, JsonElement>(row.Data) },
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        });
    }

    /// <summary>Defaults for keys a new row leaves out.</summary>
    public static void ApplyDefaults(FakeList l, FakeUser actor, Dictionary<string, JsonElement> data)
    {
        foreach (var f in ActiveFields(l))
        {
            if (data.ContainsKey(f.Key)) continue;
            if (FieldValues.DefaultFor(f, actor.Id, DateTimeOffset.UtcNow) is { } v) data[f.Key] = v;
        }
        foreach (var k in data.Where(kv => kv.Value.ValueKind == JsonValueKind.Null).Select(kv => kv.Key).ToList()) data.Remove(k);
    }

    /// <summary>422s for a new row: undeclared keys and invalid values (details.fields).</summary>
    public static Dictionary<string, string> RowErrors(FakeList l, IReadOnlyDictionary<string, JsonElement> data, bool partial = false) =>
        FieldValues.ValidateRow(ActiveFields(l), data, partial);

    public static FakeHttpException RowValidation(Dictionary<string, string> errors)
    {
        var undeclared = errors.Where(e => e.Value == "undeclared_key").Select(e => e.Key).ToList();
        if (undeclared.Count > 0)
            return new FakeHttpException(422, "undeclared_key", $"This list has no field “{undeclared[0]}”.",
                new { fields = undeclared.ToDictionary(k => k, _ => "undeclared_key") });
        return new FakeHttpException(422, "validation_failed", "Check the highlighted fields.", new { fields = errors });
    }

    // ── Seeds ──

    private void SeedTemplates()
    {
        Templates.Add(new ListTemplate
        {
            Id = "lt_TASKS0000000000000000000001",
            Scope = "global",
            Name = "Task tracker",
            Description = "Tasks with a status, priority and due date.",
            Builtin = true,
            Category = "Work",
            Icon = "checklist",
            Fields =
            [
                new TemplateField { Key = "task", Label = "Task", Type = FieldTypes.Text, Required = true, DisplayOrder = 0 },
                new TemplateField
                {
                    Key = "status", Label = "Status", Type = FieldTypes.Select, DisplayOrder = 1,
                    Options = [new() { Value = "todo", Label = "To do", Color = "#6B7280" }, new() { Value = "doing", Label = "Doing", Color = "#2563EB" }, new() { Value = "done", Label = "Done", Color = "#16A34A" }],
                    DefaultValue = JsonValues.From("todo"),
                },
                new TemplateField { Key = "priority", Label = "Priority", Type = FieldTypes.Priority, DisplayOrder = 2 },
                new TemplateField { Key = "due", Label = "Due", Type = FieldTypes.Date, DisplayOrder = 3 },
            ],
            SampleRows =
            [
                new() { ["task"] = JsonValues.From("Write the plan"), ["status"] = JsonValues.From("doing"), ["priority"] = JsonValues.From("high") },
                new() { ["task"] = JsonValues.From("Review the draft"), ["status"] = JsonValues.From("todo"), ["due"] = JsonValues.From("2027-01-15") },
            ],
        });
        Templates.Add(new ListTemplate
        {
            Id = "lt_BOOKS0000000000000000000002",
            Scope = "global",
            Name = "Reading list",
            Description = "Books to read, with ratings.",
            Builtin = true,
            Powered = true,
            Category = "Personal",
            Icon = "book",
            Fields =
            [
                new TemplateField { Key = "title", Label = "Title", Type = FieldTypes.Text, Required = true, DisplayOrder = 0 },
                new TemplateField { Key = "author", Label = "Author", Type = FieldTypes.Text, DisplayOrder = 1 },
                new TemplateField { Key = "finished", Label = "Finished", Type = FieldTypes.Boolean, DisplayOrder = 2 },
                new TemplateField { Key = "rating", Label = "Rating", Type = FieldTypes.Rating, DisplayOrder = 3 },
            ],
            SampleRows = [new() { ["title"] = JsonValues.From("Middlemarch"), ["author"] = JsonValues.From("George Eliot") }],
        });
    }

    private void SeedRepos()
    {
        var repo = new FakeRepo { Owner = "interlined-labs", Name = "roadmap" };
        repo.Issues.Add(new GitHubIssue { Number = 1, Title = "Offline mode", Body = "Queue writes while offline.", State = "open", Labels = ["feature"], Url = "https://github.com/interlined-labs/roadmap/issues/1", CreatedAt = "2026-11-01T10:00:00Z", UpdatedAt = "2026-11-02T10:00:00Z" });
        repo.Issues.Add(new GitHubIssue { Number = 2, Title = "Crash on resume", Body = "After sleep.", State = "open", Labels = ["bug"], Assignees = ["ada-gh"], Url = "https://github.com/interlined-labs/roadmap/issues/2", CreatedAt = "2026-11-03T10:00:00Z", UpdatedAt = "2026-11-03T10:00:00Z" });
        Repos["interlined-labs/roadmap"] = repo;
        Repos["ada/notes"] = new FakeRepo { Owner = "ada", Name = "notes" };
    }

    public static string Iso(DateTimeOffset d) => d.ToString("O", CultureInfo.InvariantCulture);
}

public sealed class FakeList
{
    public required string Id { get; init; }
    public required string OwnerId { get; set; }
    public string OwnerHandle { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string? Slug { get; set; }
    public string Visibility { get; set; } = "private";
    public string? FolderId { get; set; }
    public string? ParentListId { get; set; }
    public string Source { get; set; } = "local";
    public string? GitHubRepo { get; set; }
    public bool Collaborative { get; set; }
    public bool SearchableRows { get; set; }
    public long SchemaVersion { get; set; } = 1;
    public List<Field> Fields { get; } = new();
    public List<FakeRow> Rows { get; } = new();
    public List<View> Views { get; } = new();
    public Dictionary<string, ViewPrefs> Prefs { get; } = new();
    public Dictionary<string, string> Grants { get; } = new();
    public Dictionary<string, string> Watchers { get; } = new();
    public Dictionary<string, JsonElement>? CreatedFrom { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }

    public IEnumerable<FakeRow> LiveRows => Rows.Where(r => !r.Deleted);
}

public sealed class FakeRow
{
    public required string Id { get; init; }
    public Dictionary<string, JsonElement> Data { get; set; } = new();
    public string Position { get; set; } = "";
    public long Version { get; set; } = 1;
    public string? ExternalRef { get; set; }
    public string? CreatedBy { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Deleted { get; set; }
    public List<RowHistoryEntry> History { get; } = new();
    public List<RowComment> Comments { get; } = new();
}

public sealed class FakeFolder
{
    public required ListFolder Folder { get; init; }
    public Dictionary<string, string> Watchers { get; } = new();
}

public sealed class FakeGeneration
{
    public required string Id { get; init; }
    public required string OwnerId { get; init; }
    public required string Feature { get; init; }
    public string Status { get; set; } = "running";
    public JsonElement? Output { get; set; }
    public string? Kind { get; set; }
    public AiGenerationError? Error { get; set; }
    public AiGenerationApplied? Applied { get; set; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
}

public sealed class FakeRepo
{
    public string Owner { get; init; } = "";
    public string Name { get; init; } = "";
    public string FullName => Owner + "/" + Name;
    public List<GitHubIssue> Issues { get; } = new();
    public List<GitHubComment> Comments { get; } = new();
}

public sealed record FakeMessageSource(string AuthorId, string AuthorHandle, string Text, DateTimeOffset CreatedAt, IReadOnlyList<string>? Tags = null);
