using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InterlinedList.Core.Json;
using InterlinedList.Core.Lists;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.Lists;

/// <summary>Create from… (<c>/v1/materialize</c>): proposals from messages, lists, rows, documents and selections.</summary>
internal static class MaterializeEndpoints
{
    private sealed record Proposal(string Title, List<Field> Fields, List<Dictionary<string, JsonElement>> Rows, string Markdown, string Message,
        List<(string Type, string Id)> Sources, List<string> Tags, bool Truncated);

    public static void Map(WebApplication app, FakeServerHost host, ListsStore store)
    {
        var state = host.State;

        app.MapPost("/v1/materialize/preview", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var target = Target(body);
            var p = Build(u, body, store);
            return FakeHttp.Json(new MaterializePreview
            {
                Target = target,
                Title = p.Title,
                Sources = p.Sources.Select(s => new MaterializePreviewSourcesItem { Type = s.Type, Id = s.Id }).ToList(),
                Truncated = p.Truncated,
                Fields = target is "list" or "list_and_document" ? p.Fields : null,
                Rows = target is "list" or "list_and_document" ? p.Rows : null,
                Markdown = target is "document" or "list_and_document" ? p.Markdown : null,
                Message = target == "message" ? p.Message : null,
                Tags = p.Tags,
            });
        });

        app.MapPost("/v1/materialize", async (HttpContext ctx) =>
        {
            var u = ctx.Writer(host);
            var body = await FakeHttp.BodyAsync(ctx);
            var target = Target(body);
            var p = Build(u, body, store);
            var title = p.Title;
            var fields = p.Fields;
            var rows = p.Rows;
            var markdown = p.Markdown;
            var message = p.Message;
            var tags = p.Tags;
            if (body.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.Object)
            {
                if (preview.Str("title") is { Length: > 0 } t) title = t;
                if (preview.Has("fields")) fields = ListsCrudEndpoints.ReadFields(preview);
                if (preview.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array)
                    rows = r.Deserialize<List<Dictionary<string, JsonElement>>>(IlJson.Options)!;
                if (preview.Str("markdown") is { } md) markdown = md;
                if (preview.Str("message") is { } msg) message = msg;
                if (preview.Has("tags")) tags = preview.StrList("tags");
            }

            string? listId = null, documentId = null, draftId = null;
            var opLists = new List<string>();
            var opDocs = new List<string>();
            var opDrafts = new List<string>();
            if (target is "list" or "list_and_document")
            {
                store.CheckListLimit(u);
                var list = store.NewList(u, title);
                list.Fields.AddRange(fields);
                var errors = ListsCrudEndpoints.ValidateRows(list, rows.Cast<IReadOnlyDictionary<string, JsonElement>>().ToList());
                if (errors.Count > 0)
                {
                    lock (store.Gate) store.Lists.Remove(list.Id);
                    var fieldErrors = errors.SelectMany(e => e.Fields.Select(f => ($"rows.{e.Index}.{f.Key}", f.Value))).ToDictionary(x => x.Item1, x => x.Item2);
                    throw new FakeHttpException(422, "validation_failed", "Some values don't fit their column.", new { fields = fieldErrors });
                }
                list.CreatedFrom = new() { ["materialized_from"] = JsonValues.From(p.Sources.Select(s => new { type = s.Type, id = s.Id })) };
                var created = rows.Select(data => store.AddRow(list, u, new Dictionary<string, JsonElement>(data))).ToList();
                if (created.Count > 0)
                    host.Realtime.Publish("list/" + list.Id, "row.created", new { row_ids = created.Select(c => c.Id).ToList(), count = created.Count });
                listId = list.Id;
                opLists.Add(list.Id);
            }
            if (target is "document" or "list_and_document")
            {
                if (u.Plan == "free" && state.DocumentCount(u) >= 5)
                    throw new FakeHttpException(403, "limit_reached", "Free plan: 5 of 5 documents used. Upgrade to Standard to create more.", new { limit = 5, used = state.DocumentCount(u) });
                documentId = store.CreateDocument?.Invoke(u, title, markdown) ?? FakeIds.New("d_");
                lock (store.Gate) store.Documents[documentId] = (u.Id, title, markdown);
                opDocs.Add(documentId);
            }
            if (target == "message")
            {
                draftId = store.CreateDraft?.Invoke(u, message) ?? FakeIds.New("m_");
                lock (store.Gate) store.Drafts.Add((u.Id, message));
                opDrafts.Add(draftId);
            }

            var opId = FakeIds.New("mop_");
            lock (store.Gate) store.MaterializeOps[opId] = (u.Id, opLists, opDocs, opDrafts);
            var from = (listId, documentId, draftId) switch
            {
                ({ } l, _, _) => ("list", l),
                (_, { } d, _) => ("document", d),
                _ => ("message", draftId!),
            };
            return FakeHttp.Json(new MaterializeResult
            {
                OpId = opId,
                UndoUntil = DateTimeOffset.UtcNow.AddMinutes(10).ToString("O"),
                ListId = listId,
                DocumentId = documentId,
                DraftMessageId = draftId,
                References = p.Sources.Select(s => new ResourceReference
                {
                    Id = FakeIds.New("ref_"), FromType = from.Item1, FromId = from.Item2, ToType = s.Type, ToId = s.Id, Kind = "copy",
                }).ToList(),
                Tags = tags,
                Sources = p.Sources.Select(s => new MaterializeResultSourcesItem { Type = s.Type, Id = s.Id }).ToList(),
                Truncated = p.Truncated,
            }, 201);
        });

        app.MapDelete("/v1/materialize/{opId}", (HttpContext ctx, string opId) =>
        {
            var u = ctx.Writer(host);
            lock (store.Gate)
            {
                if (!store.MaterializeOps.TryGetValue(opId, out var op) || op.OwnerId != u.Id) throw FakeHttp.NotFound();
                store.MaterializeOps.Remove(opId);
                foreach (var l in op.ListIds) if (store.Lists.TryGetValue(l, out var list)) list.DeletedAt = DateTimeOffset.UtcNow;
                foreach (var d in op.DocumentIds) store.Documents.Remove(d);
                return FakeHttp.Json(new MaterializeUndone { OpId = opId });
            }
        });
    }

    private static string Target(JsonElement body)
    {
        var target = body.Str("target") ?? "";
        if (target is not ("list" or "document" or "list_and_document" or "message")) throw FakeHttp.Validation("target", "Choose list, document, list_and_document or message.");
        return target;
    }

    private static Proposal Build(FakeUser u, JsonElement body, ListsStore store)
    {
        if (!body.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object) throw FakeHttp.Validation("source", "Required.");
        var type = source.Str("type") ?? "";
        var ids = source.StrList("ids");
        var optionsTitle = body.TryGetProperty("options", out var o) ? o.Str("title") : null;
        switch (type)
        {
            case "messages":
            case "thread":
            {
                if (ids.Count == 0) throw FakeHttp.Validation("source.ids", "Choose at least one message.");
                var messages = ids.Select(id => (Id: id, Msg: (store.MessageLookup?.Invoke(u, id)) ?? (store.Messages.TryGetValue(id, out var m) ? m : null)))
                    .Select(x => x.Msg is null ? throw FakeHttp.Validation("source.ids", $"{x.Id}: not_found") : (x.Id, Msg: x.Msg)).ToList();
                var fields = new List<Field>
                {
                    new() { Key = "content", Label = "Content", Type = FieldTypes.Textarea, DisplayOrder = 0 },
                    new() { Key = "author", Label = "Author", Type = FieldTypes.Text, DisplayOrder = 1 },
                    new() { Key = "posted_at", Label = "Posted", Type = FieldTypes.DateTime, DisplayOrder = 2 },
                    new() { Key = "link", Label = "Link", Type = FieldTypes.Url, DisplayOrder = 3 },
                };
                var rows = messages.Select(m => new Dictionary<string, JsonElement>
                {
                    ["content"] = JsonValues.From(m.Msg.Text),
                    ["author"] = JsonValues.From("@" + m.Msg.AuthorHandle),
                    ["posted_at"] = JsonValues.From(FieldValues.FormatDateTime(m.Msg.CreatedAt)),
                    ["link"] = JsonValues.From($"https://interlinedlist.com/@{m.Msg.AuthorHandle}/{m.Id}"),
                }).ToList();
                var md = new StringBuilder($"# {optionsTitle ?? "Messages"}\n\n");
                foreach (var m in messages) md.Append($"- **@{m.Msg.AuthorHandle}** ({m.Msg.CreatedAt:yyyy-MM-dd}): {m.Msg.Text}\n");
                var text = "Highlights:\n" + string.Join("\n", messages.Select(m => "• " + m.Msg.Text));
                return new Proposal(optionsTitle ?? (messages.Count == 1 ? Short(messages[0].Msg.Text) : $"{messages.Count} messages"), fields, rows, md.ToString(),
                    text.Length > 666 ? text[..665] + "…" : text, messages.Select(m => ("message", m.Id)).ToList(),
                    messages.SelectMany(m => m.Msg.Tags ?? []).Distinct().Take(10).ToList(), false);
            }
            case "list":
            case "rows":
            {
                var listId = type == "list" ? (ids.FirstOrDefault() ?? source.Str("list_id")) : source.Str("list_id");
                var list = store.Get(listId ?? "", u);
                var fields = ListsStore.ActiveFields(list);
                var rows = list.LiveRows.Where(r => type == "list" || ids.Contains(r.Id)).OrderBy(r => r.Position, StringComparer.Ordinal).ToList();
                var truncated = rows.Count > 500;
                var md = new StringBuilder($"# {list.Title}\n\n| {string.Join(" | ", fields.Select(f => f.Label))} |\n|{string.Concat(fields.Select(_ => " --- |"))}\n");
                foreach (var r in rows.Take(500))
                    md.Append("| ").Append(string.Join(" | ", fields.Select(f => FieldValues.Format(f, r.Data.TryGetValue(f.Key, out var v) ? v : null)))).Append(" |\n");
                List<(string Type, string Id)> sources = type == "list" ? [("list", list.Id)] : rows.Select(r => ("row", r.Id)).ToList();
                return new Proposal(optionsTitle ?? list.Title, fields, rows.Take(500).Select(r => new Dictionary<string, JsonElement>(r.Data)).ToList(), md.ToString(),
                    $"{list.Title}: {rows.Count} rows", sources, [], truncated);
            }
            case "document":
            case "selection":
            {
                string title, markdown;
                if (type == "document")
                {
                    var id = ids.FirstOrDefault() ?? throw FakeHttp.Validation("source.ids", "Choose a document.");
                    var doc = store.DocumentLookup?.Invoke(u, id) ?? (store.Documents.TryGetValue(id, out var d) ? (d.Title, d.Markdown) : throw FakeHttp.Validation("source.ids", "not_found"));
                    (title, markdown) = doc;
                }
                else
                {
                    markdown = source.TryGetProperty("selection", out var sel) ? sel.Str("text") ?? "" : "";
                    if (markdown.Trim().Length == 0) throw FakeHttp.Validation("source.selection.text", "Select some text.");
                    title = Short(markdown.Split('\n').First(l => l.Trim().Length > 0).TrimStart('#', ' ', '-', '*'));
                }
                var (fields, rows) = ParseMarkdown(markdown);
                List<(string Type, string Id)> srcs = type == "document" ? [("document", ids[0])] : ids.Select(i => ("document", i)).ToList();
                return new Proposal(optionsTitle ?? title, fields, rows, markdown, Short(markdown.Replace('\n', ' '), 600), srcs, [], false);
            }
            default:
                throw new FakeHttpException(400, "unsupported_for_source", $"“{type}” sources aren't supported here.");
        }
    }

    private static string Short(string text, int max = 60)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>The largest Markdown table → typed fields; else list items → rows (with done and section).</summary>
    private static (List<Field>, List<Dictionary<string, JsonElement>>) ParseMarkdown(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var tables = new List<List<string[]>>();
        List<string[]>? current = null;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.StartsWith('|') && t.EndsWith('|'))
            {
                var cells = t.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                if (cells.All(c => Regex.IsMatch(c, "^:?-{3,}:?$"))) continue;
                current ??= new List<string[]>();
                current.Add(cells);
            }
            else if (current is not null) { tables.Add(current); current = null; }
        }
        if (current is not null) tables.Add(current);

        if (tables.OrderByDescending(t => t.Count).FirstOrDefault() is { Count: >= 2 } table)
        {
            var header = table[0];
            var keys = new List<string>();
            var fields = header.Select((h, i) =>
            {
                var key = FieldKeys.Derive(h, keys);
                keys.Add(key);
                var column = table.Skip(1).Select(r => i < r.Length ? r[i] : "").Where(v => v.Length > 0).ToList();
                return new Field { Key = key, Label = h.Length == 0 ? key : h, Type = Infer(column), DisplayOrder = i };
            }).ToList();
            var rows = table.Skip(1).Select(r =>
            {
                var data = new Dictionary<string, JsonElement>();
                for (var i = 0; i < fields.Count && i < r.Length; i++)
                    if (FieldValues.Parse(fields[i], r[i]) is { Ok: true, Value: { } v }) data[fields[i].Key] = v;
                return data;
            }).ToList();
            return (fields, rows);
        }

        var items = new List<(string Text, bool? Done, string? Section)>();
        string? section = null;
        foreach (var line in lines)
        {
            var heading = Regex.Match(line, @"^\s*#{1,6}\s+(.+)$");
            if (heading.Success) { section = heading.Groups[1].Value.Trim(); continue; }
            var item = Regex.Match(line, @"^\s*(?:[-*+]|\d+\.)\s+(?:\[(?<x>[ xX])\]\s+)?(?<t>.+)$");
            if (item.Success)
                items.Add((item.Groups["t"].Value.Trim(), item.Groups["x"].Success ? item.Groups["x"].Value.Trim().Length > 0 : null, section));
        }
        if (items.Count == 0)
            items = lines.Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).Select(l => (l.Trim(), (bool?)null, (string?)null)).ToList();
        var result = new List<Field> { new() { Key = "item", Label = "Item", Type = FieldTypes.Text, DisplayOrder = 0 } };
        var hasDone = items.Any(i => i.Done is not null);
        var sections = items.Select(i => i.Section).Where(s => s is not null).Distinct().ToList();
        if (hasDone) result.Add(new Field { Key = "done", Label = "Done", Type = FieldTypes.Boolean, DisplayOrder = 1 });
        if (sections.Count > 0)
            result.Add(new Field
            {
                Key = "section", Label = "Section", Type = FieldTypes.Select, DisplayOrder = result.Count,
                Options = sections.Select(s => new FieldOption { Value = FieldKeys.Derive(s), Label = s! }).ToList(),
            });
        var data = items.Select(i =>
        {
            var d = new Dictionary<string, JsonElement> { ["item"] = JsonValues.From(i.Text.Length > 1000 ? i.Text[..1000] : i.Text) };
            if (hasDone && i.Done is { } done) d["done"] = JsonValues.From(done);
            if (i.Section is { } s) d["section"] = JsonValues.From(FieldKeys.Derive(s));
            return d;
        }).ToList();
        return (result, data);
    }

    private static string Infer(List<string> values)
    {
        if (values.Count == 0) return FieldTypes.Text;
        if (values.All(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _))) return FieldTypes.Number;
        if (values.All(v => Regex.IsMatch(v, @"^\d{4}-\d{2}-\d{2}$"))) return FieldTypes.Date;
        if (values.All(v => FieldValues.ParseBool(v) is not null)) return FieldTypes.Boolean;
        if (values.All(v => v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return FieldTypes.Url;
        return values.Any(v => v.Length > 200) ? FieldTypes.Textarea : FieldTypes.Text;
    }
}
