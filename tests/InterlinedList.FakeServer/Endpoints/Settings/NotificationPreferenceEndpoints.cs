using System.Text.Json;
using InterlinedList.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InterlinedList.FakeServer.Endpoints.AccountSettings;

/// <summary><c>GET/PUT /v1/me/notification-preferences</c>: the matrix with the contract's published defaults.</summary>
internal static class NotificationPreferenceEndpoints
{
    /// <summary>Defaults from the <c>NotificationMatrix</c> descriptions in the contract.</summary>
    public static readonly IReadOnlyDictionary<string, (bool InApp, bool Push, string Email)> Defaults =
        new Dictionary<string, (bool, bool, string)>
        {
            ["social.follow"] = (true, true, "off"),
            ["social.follow_request"] = (true, true, "immediate"),
            ["social.follow_approved"] = (true, false, "off"),
            ["org.membership"] = (true, false, "off"),
            ["message.reply"] = (true, true, "digest"),
            ["message.mention"] = (true, true, "immediate"),
            ["message.dig"] = (true, false, "off"),
            ["message.push"] = (true, false, "off"),
            ["message.scheduled_published"] = (true, false, "off"),
            ["org.message"] = (true, false, "off"),
            ["syndication.failed"] = (true, true, "off"),
            ["integration.reconnect"] = (true, true, "immediate"),
            ["share.granted"] = (true, false, "immediate"),
            ["share.invite"] = (false, false, "immediate"),
            ["list.row_comment"] = (true, true, "off"),
            ["doc.comment"] = (true, true, "off"),
            ["list.mention"] = (true, true, "immediate"),
            ["doc.mention"] = (true, true, "immediate"),
            ["watch.digest"] = (false, false, "digest"),
            ["dm.message"] = (false, true, "off"),
            ["moderation.report_update"] = (true, false, "off"),
            ["account.standing"] = (true, false, "immediate"),
        };

    private static AppSettingsNotificationMatrixValue Default(string key) =>
        new() { InApp = Defaults[key].InApp, Push = Defaults[key].Push, Email = Defaults[key].Email };

    public static void Map(WebApplication app, FakeServerHost host)
    {
        var store = host.State.Store<SettingsStore>();

        Dictionary<string, AppSettingsNotificationMatrixValue> Matrix(FakeUser u)
        {
            var s = store.For(u);
            lock (store.Gate)
            {
                var result = new Dictionary<string, AppSettingsNotificationMatrixValue>();
                foreach (var key in Defaults.Keys)
                    result[key] = s.Matrix?.GetValueOrDefault(key) ?? Default(key);
                result["account.standing"].InApp = true; // always delivered in-app
                return result;
            }
        }

        app.MapGet("/v1/me/notification-preferences", (HttpContext ctx) => FakeHttp.Json(new { matrix = Matrix(ctx.User(host)) }));
        app.MapPut("/v1/me/notification-preferences", async (HttpContext ctx) =>
        {
            var u = ctx.User(host);
            var body = await FakeHttp.BodyAsync(ctx);
            if (!body.TryGetProperty("matrix", out var matrix) || matrix.ValueKind != JsonValueKind.Object)
                throw FakeHttp.Validation("matrix", "Required.");
            var next = new Dictionary<string, AppSettingsNotificationMatrixValue>();
            foreach (var p in matrix.EnumerateObject())
            {
                if (!Defaults.ContainsKey(p.Name)) throw FakeHttp.Validation("matrix." + p.Name, "Unknown category.");
                var email = p.Value.Str("email");
                if (p.Value.Bool("in_app") is not { } inApp || p.Value.Bool("push") is not { } push || email is not ("immediate" or "digest" or "off"))
                    throw FakeHttp.Validation("matrix." + p.Name, "Send in_app, push and email.");
                next[p.Name] = new AppSettingsNotificationMatrixValue { InApp = inApp, Push = push, Email = email };
            }
            // Replaces the whole matrix: categories left out go back to their defaults.
            lock (store.Gate) store.For(u).Matrix = next;
            return FakeHttp.Json(new { matrix = Matrix(u) });
        });
    }
}
