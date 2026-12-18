using System.Globalization;
using InterlinedList.Api.Clients;
using InterlinedList.Core.Models;
using InterlinedList.Presentation.Services;

namespace InterlinedList.Presentation.AccountSettings;

/// <summary>
/// Decides whether the app may raise a Windows toast for a notification right now (spec §10.5,
/// gaps.md G14/G37). Windows has no server push yet, so "push on this PC" means toasts the app
/// raises itself from realtime <c>notification.created</c>; this policy applies the person's push
/// choices locally:
/// <list type="number">
/// <item>the category's <b>Push</b> column must be on (from the matrix loaded by Settings →
/// Notifications, or the published defaults until it's loaded);</item>
/// <item>pushes must not be paused (<c>push_paused_until</c> in the future);</item>
/// <item>"now" must be outside quiet hours (<c>notification_quiet_hours {enabled, start, end}</c>,
/// in the account's time zone, falling back to this PC's zone). Ranges that cross midnight
/// (22:00–07:00) are handled; start == end means all day.</item>
/// </list>
/// Usage (for example in the notifications view model):
/// <code>if (toastPolicy.ShouldShow(notification.Type, DateTimeOffset.UtcNow)) notifier.Show(…);</code>
/// Call <see cref="EnsureLoadedAsync"/> once after sign-in so the person's matrix is used rather
/// than the defaults. The server applies the same rules to its own pushes; this covers toasts.
/// </summary>
public sealed class LocalToastPolicy(AppSession session, NotificationMatrixStore matrix, SettingsClient settings)
{
    /// <summary>True when a toast for <paramref name="category"/> may be shown at <paramref name="now"/>.</summary>
    public bool ShouldShow(string category, DateTimeOffset now)
    {
        var key = NotificationCategories.CategoryForType(category);
        var row = matrix.Get(session.Account?.AccountId, key);
        if (row is not null && !row.Push) return false;

        var resolved = session.Settings?.Resolved;
        if (IsPaused(resolved?.PushPausedUntil, now)) return false;
        if (IsInQuietHours(resolved?.NotificationQuietHours, now, TimeZoneFor(session.Settings))) return false;
        return true;
    }

    /// <summary>Loads the person's matrix if it isn't loaded for the active account yet.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        var account = session.Account?.AccountId;
        if (account is null || matrix.IsFor(account)) return;
        var loaded = await settings.GetNotificationPreferencesAsync(ct).ConfigureAwait(false);
        matrix.Set(account, loaded);
    }

    public static bool IsPaused(string? pausedUntil, DateTimeOffset now) =>
        !string.IsNullOrEmpty(pausedUntil) &&
        DateTimeOffset.TryParse(pausedUntil, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) &&
        until > now;

    public static bool IsInQuietHours(AppSettingsNotificationQuietHours? quiet, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (quiet is null || quiet.Enabled != true) return false;
        if (!TryParseTime(quiet.Start, out var start) || !TryParseTime(quiet.End, out var end)) return false;
        var local = TimeZoneInfo.ConvertTime(now, zone).TimeOfDay;
        if (start == end) return true;
        return start < end
            ? local >= start && local < end
            : local >= start || local < end; // crosses midnight
    }

    public static bool TryParseTime(string? text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text ?? "", ["hh\\:mm", "h\\:mm"], CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);

    /// <summary>The account's IANA zone (<c>global.timezone</c>), or this PC's zone.</summary>
    public static TimeZoneInfo TimeZoneFor(Settings? settings)
    {
        var id = settings?.Global.Timezone;
        if (!string.IsNullOrEmpty(id))
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Local;
    }
}
