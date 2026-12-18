using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary><c>POST /v1/lists</c> body (<c>postV1ListsBody_ListCreate</c>).</summary>
public sealed class ListCreateRequest
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("folder_id")] public string? FolderId { get; set; }
    [JsonPropertyName("parent_list_id")] public string? ParentListId { get; set; }
    /// <summary><c>private</c>, <c>link</c>, <c>org</c> or <c>public</c>.</summary>
    [JsonPropertyName("visibility")] public string? Visibility { get; set; }
    [JsonPropertyName("org_id")] public string? OrgId { get; set; }
    /// <summary>The schema; ignored when <see cref="TemplateId"/> is set.</summary>
    [JsonPropertyName("fields")] public List<Field>? Fields { get; set; }
    [JsonPropertyName("template_id")] public string? TemplateId { get; set; }
    /// <summary>Mirror a GitHub repository's issues (fixed schema).</summary>
    [JsonPropertyName("source")] public GitHubListSource? Source { get; set; }
    /// <summary>Rows to add, validated like <c>rows:batch</c> (all or nothing, ≤ 500).</summary>
    [JsonPropertyName("initial_rows")] public List<Dictionary<string, JsonElement>>? InitialRows { get; set; }
}

public sealed class GitHubListSource
{
    [JsonPropertyName("type")] public string Type { get; set; } = "github";
    [JsonPropertyName("owner")] public string Owner { get; set; } = "";
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
}

/// <summary><c>GET /v1/lists</c> filters.</summary>
public sealed record ListsQuery(string Scope = "mine", string? FolderId = null, string? Q = null, bool IncludeTotal = false);

/// <summary>
/// <c>GET /v1/lists/{id}/rows</c> options. Keyset paging with <see cref="Cursor"/>, or numbered
/// pages with <see cref="Offset"/> (0–10,000) and <see cref="IncludeTotal"/> (capped at 10,000).
/// Only one sort key.
/// </summary>
public sealed record RowsQuery
{
    public int Limit { get; init; } = 50;
    public string? Cursor { get; init; }
    public int? Offset { get; init; }
    public bool IncludeTotal { get; init; }
    public string? ViewId { get; init; }
    public RuleGroupNode? Filter { get; init; }
    /// <summary>A field key, <c>position</c>, <c>created_at</c> or <c>updated_at</c>.</summary>
    public string? SortField { get; init; }
    public bool SortDescending { get; init; }
    public string? Q { get; init; }

    public const int MaxOffset = 10_000;

    public Dictionary<string, string?> ToQuery()
    {
        var q = new Dictionary<string, string?>
        {
            ["limit"] = Limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (Cursor is not null) q["cursor"] = Cursor;
        else if (Offset is { } o) q["offset"] = Math.Clamp(o, 0, MaxOffset).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (IncludeTotal) q["include"] = "total";
        if (ViewId is not null) q["view_id"] = ViewId;
        if (Filter is { Items.Count: > 0 } f) q["filter"] = RuleGroups.ToJsonString(f);
        if (!string.IsNullOrEmpty(SortField)) q["sort"] = SortField + (SortDescending ? ":desc" : ":asc");
        if (!string.IsNullOrWhiteSpace(Q)) q["q"] = Q.Trim();
        return q;
    }
}

public sealed class RowsBatchResult
{
    [JsonPropertyName("data")] public List<ListRow> Data { get; set; } = new();
    [JsonPropertyName("count")] public long Count { get; set; }
}

public sealed class RowsBatchDeleteResult
{
    [JsonPropertyName("row_ids")] public List<string> RowIds { get; set; } = new();
    [JsonPropertyName("count")] public long Count { get; set; }
}

/// <summary>A row write: the saved row, or the server's <c>409 version_conflict</c> payload.</summary>
public sealed record RowSaveResult(ListRow? Row, RowVersionConflict? Conflict)
{
    public bool Saved => Row is not null;
}

/// <summary>A rejected batch: <c>details.rows[] {index, code, fields}</c>.</summary>
public sealed class RowBatchError
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("fields")] public Dictionary<string, string>? Fields { get; set; }
}

public sealed class ViewsResponse
{
    [JsonPropertyName("data")] public List<View> Data { get; set; } = new();
    [JsonPropertyName("prefs")] public ViewPrefs Prefs { get; set; } = new();
}

/// <summary><c>POST/PATCH …/views</c> body; unset properties aren't sent.</summary>
public sealed class ViewInput
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    [JsonPropertyName("config")] public ViewConfig? Config { get; set; }
    /// <summary><c>personal</c> or <c>shared</c> (create only; shared needs manager+).</summary>
    [JsonPropertyName("scope")] public string? Scope { get; set; }
    [JsonPropertyName("is_default")] public bool? IsDefault { get; set; }
}

public sealed class ContributorsResponse
{
    [JsonPropertyName("data")] public List<ListContributor> Data { get; set; } = new();
    [JsonPropertyName("total")] public long Total { get; set; }
}

public sealed class ListImportStarted
{
    [JsonPropertyName("import_id")] public string ImportId { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
}

public sealed class ListSyncStarted
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
}

/// <summary><c>GET …/export</c>: the file inline (small lists) or an export job (<c>202 {export_id}</c>).</summary>
public sealed record ListExportResult(string? Content, string? ContentType, string? ExportId)
{
    public bool IsInline => ExportId is null;
}

public sealed class FieldOrderResponse
{
    [JsonPropertyName("data")] public List<Field> Data { get; set; } = new();
}
