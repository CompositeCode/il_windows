using System.Text.Json;
using System.Text.Json.Serialization;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// AI previews (Standard only). <c>POST /v1/ai/preview</c> answers 202; the result streams on
/// <c>user/{usr}</c> as <c>ai.delta</c> / <c>ai.done</c> / <c>ai.error</c>, or can be polled with
/// <c>GET /v1/ai/generations/{id}</c> when the socket is down.
/// </summary>
public sealed class AiClient(ApiClient api)
{
    public Task<AiStatus> GetStatusAsync(CancellationToken ct = default) =>
        api.GetAsync<AiStatus>("/v1/ai/status", null, ct);

    public Task<AiGenerationStarted> PreviewAsync(string feature, object input, object? options = null, CancellationToken ct = default) =>
        api.PostAsync<AiGenerationStarted>("/v1/ai/preview", new { feature, input, options = options ?? new { } },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);

    /// <summary>Suggests a list schema for <paramref name="topic"/>, optionally adapting a template or list (<paramref name="adapt"/>).</summary>
    public Task<AiGenerationStarted> PreviewListAsync(string topic, object? adapt = null, string? locale = null, bool documentTemplate = false, CancellationToken ct = default) =>
        PreviewAsync("generate_list",
            new AiPreviewGenerateListInput { Topic = topic, List = adapt is null ? null : JsonValues.From(adapt), Locale = locale },
            documentTemplate ? new AiPreviewGenerateListOptions { Kind = "document_template" } : null, ct);

    /// <summary>A generation's final result (the same output as <c>ai.done</c>), for polling without realtime.</summary>
    public Task<AiGeneration> GetGenerationAsync(string generationId, CancellationToken ct = default) =>
        api.GetAsync<AiGeneration>($"/v1/ai/generations/{generationId}", null, ct);

    /// <summary>
    /// Applies a preview. <paramref name="edits"/> replaces the output wholesale and must have the
    /// feature's <c>AiEdits&lt;Feature&gt;</c> shape: a wrongly shaped value can create nothing yet
    /// still report <c>ai.applied</c>, so it's checked here before sending.
    /// </summary>
    public Task<AiApplying> ConfirmAsync(string generationId, string feature, JsonElement? edits, CancellationToken ct = default)
    {
        if (edits is { } e && AiEdits.Check(feature, e) is { } problem)
            throw new ArgumentException(problem, nameof(edits));
        return api.PostAsync<AiApplying>("/v1/ai/confirm",
            edits is { } value ? new { generation_id = generationId, edits = value } : (object)new { generation_id = generationId },
            new RequestOptions { IdempotencyKey = IdempotencyKey.New() }, ct);
    }
}

/// <summary>Checks <c>edits</c> against the published <c>AiEdits*</c> shapes.</summary>
public static class AiEdits
{
    /// <summary>Null when <paramref name="edits"/> fits the feature; otherwise why not.</summary>
    public static string? Check(string feature, JsonElement edits) => feature switch
    {
        // AiEditsGenerateList / AiEditsGenerateDocument: Markdown.
        "generate_list" or "generate_document" => edits.ValueKind == JsonValueKind.String ? null : $"{feature} edits are Markdown text.",
        // AiEditsComposeAssist: {parts: string[]}.
        "compose_assist" => IsStringArray(edits, "parts") ? null : "compose_assist edits are {parts: [...]}.",
        // AiEditsScheduleSeries: {parts} or {articles: [{title, outline}]}.
        "schedule_series" => IsStringArray(edits, "parts") || IsArticles(edits) ? null : "schedule_series edits are {parts} or {articles}.",
        _ => $"{feature} previews have nothing to confirm.",
    };

    private static bool IsStringArray(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
        && a.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String);

    private static bool IsArticles(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("articles", out var a) && a.ValueKind == JsonValueKind.Array
        && a.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Object
            && x.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String
            && x.TryGetProperty("outline", out var o) && o.ValueKind == JsonValueKind.String);
}

/// <summary>The <c>generate_list</c> output (<c>AiOutputGenerateList</c>, list-schema form).</summary>
public sealed class AiListSchemaOutput
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("fields")] public List<AiListSchemaField> Fields { get; set; } = new();
    /// <summary>Up to 5 example rows keyed by field key.</summary>
    [JsonPropertyName("rows")] public List<Dictionary<string, JsonElement>> Rows { get; set; } = new();

    /// <summary>Reads an <c>ai.done</c> output; null when it's declined, unparsed or a Markdown template.</summary>
    public static AiListSchemaOutput? TryRead(JsonElement output)
    {
        if (output.ValueKind != JsonValueKind.Object || !output.TryGetProperty("fields", out var f) || f.ValueKind != JsonValueKind.Array) return null;
        try { return output.Deserialize<AiListSchemaOutput>(IlJson.Options); }
        catch (JsonException) { return null; }
    }
}

public sealed class AiListSchemaField
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = FieldTypes.Text;
    [JsonPropertyName("required")] public bool Required { get; set; }
    [JsonPropertyName("display_order")] public long DisplayOrder { get; set; }
    [JsonPropertyName("options")] public List<FieldOption>? Options { get; set; }
}
