using System.Text;
using InterlinedList.Core.Lists;
using InterlinedList.FakeServer.Endpoints.Lists;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints;

/// <summary>
/// Fake Lists endpoints (spec §8, §9): lists, fields, rows, views, folders, connections,
/// templates, Create from… (materialize), AI list generation and the GitHub endpoints
/// GitHub-backed lists use. State lives in <see cref="ListsStore"/>.
/// </summary>
public static class ListsEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var state = host.State;
        var store = state.Store<ListsStore>();

        state.ListCount = store.OwnedCount;

        var previousChannel = state.CanSeeChannel;
        state.CanSeeChannel = (user, channel) =>
        {
            if (!channel.StartsWith("list/", StringComparison.Ordinal)) return previousChannel(user, channel);
            var id = channel["list/".Length..].Split('/')[0];
            lock (store.Gate)
                return store.Lists.TryGetValue(id, out var list) && list.DeletedAt is null && store.RoleOf(list, user) is not null;
        };

        var previousImport = state.ImportHandler;
        state.ImportHandler = (user, kind, mediaId) =>
        {
            if (kind != "list_csv") { previousImport?.Invoke(user, kind, mediaId); return; }
            ImportNewList(host, store, user, mediaId);
        };

        // Keep the bytes of uploads (CSV imports read them); the fake S3 endpoint itself discards them.
        app.Use(async (ctx, next) =>
        {
            if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path == "/fake-s3/upload" && ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync();
                var key = form["key"].ToString();
                if (key.StartsWith("raw/", StringComparison.Ordinal) && form.Files.Count == 1)
                {
                    using var ms = new MemoryStream();
                    await form.Files[0].CopyToAsync(ms);
                    lock (store.Gate) store.Uploads[key["raw/".Length..]] = ms.ToArray();
                }
            }
            await next(ctx);
        });

        ListsCrudEndpoints.Map(app, host, store);
        ListSchemaEndpoints.Map(app, host, store);
        ListRowsEndpoints.Map(app, host, store);
        ListOrganizeEndpoints.Map(app, host, store);
        MaterializeEndpoints.Map(app, host, store);
        AiEndpoints.Map(app, host, store);
        GitHubEndpoints.Map(app, host, store);
    }

    /// <summary><c>POST /v1/imports {kind: list_csv}</c>: a new list from the CSV's header row (types inferred).</summary>
    private static void ImportNewList(FakeServerHost host, ListsStore store, FakeUser user, string mediaId)
    {
        if (!store.Uploads.TryGetValue(mediaId, out var bytes)) throw FakeHttp.Validation("media_id", "not_found");
        store.CheckListLimit(user);
        var table = DelimitedText.ParseCsv(Encoding.UTF8.GetString(bytes));
        if (table.Count == 0) throw FakeHttp.Validation("media_id", "The file is empty.");
        var list = store.NewList(user, "Imported list");
        var keys = new List<string>();
        for (var i = 0; i < table[0].Count; i++)
        {
            var label = table[0][i].Trim();
            var key = FieldKeys.Derive(label, keys);
            keys.Add(key);
            var column = table.Skip(1).Select(r => i < r.Count ? r[i] : "").Where(v => v.Length > 0).ToList();
            var type = column.Count > 0 && column.All(v => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                ? FieldTypes.Number
                : column.Count > 0 && column.All(v => System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{4}-\d{2}-\d{2}$")) ? FieldTypes.Date : FieldTypes.Text;
            list.Fields.Add(new Core.Models.Field { Key = key, Label = label.Length == 0 ? key : label, Type = type, DisplayOrder = i });
        }
        var rows = ListsCrudEndpoints.CsvRows(list, Encoding.UTF8.GetString(bytes), null, out var errors);
        var created = 0;
        foreach (var r in rows.Where(r => ListsStore.RowErrors(list, r).Count == 0))
        {
            store.AddRow(list, user, r);
            created++;
        }
        var job = host.State.Store<JobStore>().Jobs.LastOrDefault(j => j.Owner == user.Id && j.Kind == "import").Job;
        if (job is not null)
            job.Stats = new()
            {
                ["created"] = JsonValues.From(created),
                ["skipped"] = JsonValues.From(rows.Count - created),
                ["failed"] = JsonValues.From(errors.Count),
                ["list_id"] = JsonValues.From(list.Id),
            };
    }
}
