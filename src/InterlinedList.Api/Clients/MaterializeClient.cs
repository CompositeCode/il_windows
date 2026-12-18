using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary><c>source</c> of a materialize request.</summary>
public sealed class MaterializeSource
{
    /// <summary><c>messages</c>, <c>list</c>, <c>rows</c>, <c>document</c>, <c>selection</c>, <c>thread</c> or <c>tag</c>.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("ids")] public List<string>? Ids { get; set; }
    [JsonPropertyName("list_id")] public string? ListId { get; set; }
    [JsonPropertyName("selection")] public MaterializeSelection? Selection { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
    [JsonPropertyName("window")] public string? Window { get; set; }
}

public sealed class MaterializeSelection
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
}

public sealed class MaterializeOptions
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("layout")] public string? Layout { get; set; }
    [JsonPropertyName("group_by")] public string? GroupBy { get; set; }
    [JsonPropertyName("thread")] public bool? Thread { get; set; }
    [JsonPropertyName("mapping")] public Dictionary<string, string>? Mapping { get; set; }
}

/// <summary>The edited proposal sent back as <c>preview</c> to <c>POST /v1/materialize</c>.</summary>
public sealed class MaterializeEdits
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("fields")] public List<Field>? Fields { get; set; }
    [JsonPropertyName("rows")] public List<Dictionary<string, JsonElement>>? Rows { get; set; }
    [JsonPropertyName("markdown")] public string? Markdown { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("parts")] public List<string>? Parts { get; set; }
    [JsonPropertyName("tags")] public List<string>? Tags { get; set; }
}

public sealed class MaterializeRequest
{
    [JsonPropertyName("source")] public MaterializeSource Source { get; set; } = new();
    /// <summary><c>list</c>, <c>document</c>, <c>list_and_document</c> or <c>message</c>.</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = "list";
    [JsonPropertyName("options")] public MaterializeOptions? Options { get; set; }
    [JsonPropertyName("preview")] public MaterializeEdits? Preview { get; set; }
}

/// <summary>Create from… (spec §9): preview (creates nothing), then create from the edited preview.</summary>
public sealed class MaterializeClient(ApiClient api)
{
    public Task<MaterializePreview> PreviewAsync(MaterializeRequest request, CancellationToken ct = default) =>
        api.PostAsync<MaterializePreview>("/v1/materialize/preview", request, null, ct);

    /// <summary>Creates the target from the sources and <c>request.Preview</c> (the user's edits).</summary>
    public Task<MaterializeResult> CreateAsync(MaterializeRequest request, CancellationToken ct = default) =>
        api.PostAsync<MaterializeResult>("/v1/materialize", request, new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>Undoes a commit within 10 minutes.</summary>
    public async Task<MaterializeUndone> UndoAsync(string opId, CancellationToken ct = default) =>
        (await api.SendAsync<MaterializeUndone>(HttpMethod.Delete, $"/v1/materialize/{opId}", null, null, ct).ConfigureAwait(false)).Value;
}
