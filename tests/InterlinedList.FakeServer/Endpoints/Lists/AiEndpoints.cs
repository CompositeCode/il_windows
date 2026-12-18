using System.Globalization;
using System.Text.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>
/// AI previews (Standard only): 202, then <c>ai.delta</c>… <c>ai.done</c> (or <c>ai.error</c>) on
/// <c>user/{usr}</c>; the same result over <c>GET /v1/ai/generations/{id}</c>; confirm → <c>ai.applied</c>.
/// </summary>
internal static class AiEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        app.MapPost("/v1/ai/preview", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            if (u.Plan != "standard") throw new FakeHttpException(403, "plan_required", "AI needs InterlinedList Standard.", new { upgrade_url = "https://interlinedlist.com/upgrade" });
            var body = await FakeHttp.BodyAsync(ctx);
            var feature = body.Str("feature") ?? "";
            var input = body.TryGetProperty("input", out var i) ? i : default;
            var options = body.TryGetProperty("options", out var o) ? o : default;
            string? topic = input.ValueKind switch
            {
                JsonValueKind.String => input.GetString(),
                JsonValueKind.Object => input.Str("topic") ?? input.Str("prompt") ?? input.Str("text"),
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(topic)) throw FakeHttp.Validation("input.topic", "Say what the list is for.");
            var kind = options.ValueKind == JsonValueKind.Object ? options.Str("kind") : null;
            JsonElement? adapt = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("list", out var l) && l.ValueKind == JsonValueKind.Object ? l.Clone() : null;

            var gen = new FakeGeneration { Id = FakeIds.New("aig_"), OwnerId = u.Id, Feature = feature, Kind = kind };
            lock (store.Gate) store.Generations[gen.Id] = gen;
            var output = feature == "generate_list"
                ? kind == "document_template" ? JsonValues.From($"# {Cap(topic)}\n\n| Item | Status | Due |\n| --- | --- | --- |\n| Example | todo | 2027-01-01 |\n") : ListSchema(topic, adapt)
                : JsonValues.From("Here's a suggestion for: " + topic);

            _ = Task.Run(async () =>
            {
                await Task.Delay(store.AiDelay);
                if (topic.Contains("fail", StringComparison.OrdinalIgnoreCase))
                {
                    gen.Status = "failed";
                    gen.Error = new AiGenerationError { Code = "ai_failed", Message = "The model couldn't finish. Try again." };
                    host.Realtime.PublishToUser(u, "ai.error", new { generation_id = gen.Id, code = "ai_failed", message = gen.Error.Message });
                    return;
                }
                var text = output.GetRawText();
                var chunk = Math.Max(1, text.Length / 3 + 1);
                for (var seq = 0; seq * chunk < text.Length; seq++)
                {
                    host.Realtime.PublishToUser(u, "ai.delta", new { generation_id = gen.Id, seq, text = text.Substring(seq * chunk, Math.Min(chunk, text.Length - seq * chunk)) });
                    await Task.Delay(10);
                }
                gen.Output = output;
                gen.Status = "done";
                if (!store.DropAiDone)
                    host.Realtime.PublishToUser(u, "ai.done", new { generation_id = gen.Id, feature, output, model = "fake-model", prompt_version = "1", stop_reason = "end_turn" });
            });
            return FakeHttp.Json(new AiGenerationStarted { GenerationId = gen.Id, Channel = "/user/" + u.Usr }, 202);
        });

        app.MapGet("/v1/ai/generations/{id}", (HttpContext ctx, string id) =>
        {
            var u = ctx.User(host);
            FakeGeneration? gen;
            lock (store.Gate) store.Generations.TryGetValue(id, out gen);
            if (gen is null || gen.OwnerId != u.Id) throw FakeHttp.NotFound();
            return FakeHttp.Json(new AiGeneration
            {
                GenerationId = gen.Id,
                Feature = gen.Feature,
                Status = gen.Status,
                Output = gen.Status is "done" or "applying" or "applied" ? gen.Output : null,
                Error = gen.Error,
                Applied = gen.Applied,
                CreatedAt = gen.CreatedAt.ToString("O"),
            });
        });

        app.MapPost("/v1/ai/confirm", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            if (u.Plan != "standard") throw new FakeHttpException(403, "plan_required", "AI needs InterlinedList Standard.");
            var body = await FakeHttp.BodyAsync(ctx);
            FakeGeneration? gen;
            lock (store.Gate) store.Generations.TryGetValue(body.Str("generation_id") ?? "", out gen);
            if (gen is null || gen.OwnerId != u.Id) throw FakeHttp.NotFound();
            if (gen.Status != "done") throw new FakeHttpException(409, "invalid_state", "This preview isn't ready (or was already applied).");
            var edits = body.TryGetProperty("edits", out var e) && e.ValueKind != JsonValueKind.Null ? e : (JsonElement?)null;
            if (gen.Feature == "generate_list" && gen.Kind != "document_template")
                throw new FakeHttpException(409, "invalid_state", "List schemas need no confirm: create the list with POST /v1/lists.");
            if (edits is { } ed && gen.Feature is "generate_list" or "generate_document" && ed.ValueKind != JsonValueKind.String)
                throw FakeHttp.Validation("edits", "Send the Markdown.");
            gen.Status = "applying";
            var markdown = edits is { ValueKind: JsonValueKind.String } s ? s.GetString()! : gen.Output?.GetString() ?? "";
            _ = Task.Run(async () =>
            {
                await Task.Delay(20);
                var applied = new AiGenerationApplied();
                if (gen.Feature == "generate_list")
                {
                    var template = TemplateFromMarkdown(u, markdown);
                    lock (store.Gate) store.Templates.Add(template);
                    applied.TemplateId = template.Id;
                }
                gen.Applied = applied;
                gen.Status = "applied";
                host.Realtime.PublishToUser(u, "ai.applied", new { generation_id = gen.Id, template_id = applied.TemplateId });
            });
            return FakeHttp.Json(new AiApplying { GenerationId = gen.Id, Status = "applying" }, 202);
        });
    }

    private static string Cap(string s)
    {
        var t = s.Trim();
        if (t.Length > 60) t = t[..60].TrimEnd();
        return t.Length == 0 ? t : char.ToUpper(t[0], CultureInfo.InvariantCulture) + t[1..];
    }

    private static object F(string key, string label, string type, int order, bool required = false, IEnumerable<(string, string)>? options = null) => new Dictionary<string, object?>
    {
        ["key"] = key, ["label"] = label, ["type"] = type, ["required"] = required, ["display_order"] = order,
        ["options"] = options?.Select(o => new { value = o.Item1, label = o.Item2 }).ToList(),
    };

    private static JsonElement ListSchema(string topic, JsonElement? adapt)
    {
        if (adapt is { } a && a.TryGetProperty("fields", out var af) && af.ValueKind == JsonValueKind.Array)
        {
            var fields = af.EnumerateArray().Select((f, i) => F(f.Str("key") ?? $"field_{i}", f.Str("label") ?? "Field", f.Str("type") ?? "text", i,
                f.Bool("required") ?? false,
                f.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array
                    ? opts.EnumerateArray().Select(x => (x.Str("value") ?? "", x.Str("label") ?? "")).ToList() : null)).ToList();
            fields.Add(F("notes", "Notes", "textarea", fields.Count));
            return JsonValues.From(new
            {
                title = $"{a.Str("name") ?? a.Str("title") ?? "List"} for {topic.Trim()}",
                description = "Adapted from a template.",
                fields,
                rows = Array.Empty<object>(),
            });
        }
        if (topic.Contains("book", StringComparison.OrdinalIgnoreCase) || topic.Contains("read", StringComparison.OrdinalIgnoreCase))
            return JsonValues.From(new
            {
                title = "Reading list",
                description = "Books to read and what you thought of them.",
                fields = new[]
                {
                    F("title", "Title", "text", 0, true),
                    F("author", "Author", "text", 1),
                    F("status", "Status", "select", 2, options: [("to_read", "To read"), ("reading", "Reading"), ("done", "Done")]),
                    F("rating", "Rating", "rating", 3),
                },
                rows = new object[] { new { title = "Middlemarch", author = "George Eliot", status = "to_read" } },
            });
        return JsonValues.From(new
        {
            title = Cap(topic),
            description = $"Track {topic.Trim()}.",
            fields = new[]
            {
                F("name", "Name", "text", 0, true),
                F("status", "Status", "select", 1, options: [("todo", "To do"), ("doing", "Doing"), ("done", "Done")]),
                F("due", "Due", "date", 2),
                F("notes", "Notes", "textarea", 3),
            },
            rows = new object[] { new { name = "First item", status = "todo" }, new { name = "Second item", status = "doing", due = "2027-01-10" } },
        });
    }

    private static ListTemplate TemplateFromMarkdown(FakeUser u, string markdown)
    {
        var lines = markdown.Split('\n');
        var name = lines.FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim() ?? "AI template";
        var header = lines.FirstOrDefault(l => l.TrimStart().StartsWith('|'));
        var keys = new List<string>();
        var fields = (header?.Trim().Trim('|').Split('|') ?? ["Item"]).Select((h, i) =>
        {
            var key = FieldKeys.Derive(h.Trim(), keys);
            keys.Add(key);
            return new TemplateField { Key = key, Label = h.Trim(), Type = FieldTypes.Text, DisplayOrder = i };
        }).ToList();
        return new ListTemplate { Id = FakeIds.New("lt_"), Scope = "mine", OwnerId = u.Id, Name = name, Fields = fields, CreatedAt = DateTimeOffset.UtcNow.ToString("O") };
    }
}
