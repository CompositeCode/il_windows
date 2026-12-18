using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary>
/// Muted words. Blocks, mutes, follow requests and followers belong to the follow graph and are
/// served by the Social fakes (<c>Endpoints/Social/PeopleEndpoints.cs</c>, <c>state.Social()</c>).
/// </summary>
internal static class PrivacyEndpoints
{
    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.State.Store<SettingsStore>();

        app.MapGet("/v1/me/muted-words", (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) return FakeHttp.DataList(s.MutedWords.OrderBy(w => w.Phrase).ToList());
        });
        app.MapPost("/v1/me/muted-words", async (HttpContext ctx) =>
        {
            var s = store.For(ctx.User(host));
            var body = await FakeHttp.BodyAsync(ctx);
            var phrase = (body.Str("phrase") ?? "").Trim();
            if (phrase.Length is 0 or > 100) throw FakeHttp.Validation("phrase", "1 to 100 characters.");
            string? until = null;
            if (body.Str("until") is { } text)
            {
                if (!DateTimeOffset.TryParse(text, out var parsed)) throw FakeHttp.Validation("until", "Not a date-time.");
                until = parsed.ToUniversalTime().ToString("O");
            }
            var word = new MutedWord { Id = FakeIds.New("mw_"), Phrase = phrase, WholeWord = body.Bool("whole_word") ?? false, Until = until };
            lock (store.Gate) s.MutedWords.Add(word);
            return FakeHttp.Json(word, 201);
        });
        app.MapDelete("/v1/me/muted-words/{id}", (HttpContext ctx, string id) =>
        {
            var s = store.For(ctx.User(host));
            lock (store.Gate) s.MutedWords.RemoveAll(w => w.Id == id);
            return FakeHttp.NoContent();
        });
    }
}
