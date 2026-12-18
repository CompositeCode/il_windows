using System.Text.Json;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.AccountSettings;

namespace InterlinedList.E2E.SettingsTests;

public sealed class PreferencesAndNotificationsTests
{
    [Fact]
    public async Task Preferences_round_trip_sends_only_changed_keys_and_keeps_unknown_ones()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.AppSettings["future_flag"] = true; // a key this app doesn't know
        await app.SignInAsync(realtime: false);
        var vm = await app.SectionAsync<PreferencesSectionViewModel>();

        Assert.Equal("America/Denver", vm.Timezone);
        Assert.Equal("system", vm.Theme);
        Assert.Equal("en-US", vm.Locale);
        Assert.Contains("all SubstratalApps apps", PreferencesSectionViewModel.GlobalNote);
        Assert.Contains("future_flag", vm.OtherKeys);
        Assert.Equal(20, vm.MessagesPerPage);

        vm.DefaultVisibility = "followers";
        vm.MessagesPerPage = 50;
        vm.LinkPreviews = false;
        vm.ReducedMotion = "on";
        await vm.FlushAsync();

        var patch = Assert.Single(app.State.RequestsTo("PATCH", "/v1/me/settings")).Body();
        Assert.Equal(["default_visibility", "link_previews", "messages_per_page", "reduced_motion"],
            patch.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
        Assert.Equal(50, patch.GetProperty("messages_per_page").GetInt32());
        Assert.Equal("Saved", vm.SavedText);

        var ada = app.Server.Ada;
        Assert.Equal("followers", ada.AppSettings["default_visibility"]);
        Assert.Equal(false, ada.AppSettings["link_previews"]);
        Assert.Equal(true, ada.AppSettings["future_flag"]);
        Assert.Equal(50, app.Session.Settings?.Resolved.MessagesPerPage);

        // Global keys are SubstratalApps-owned: shown, never written here, changed on the web.
        await vm.ChangeGlobalSettingsOnWebCommand.ExecuteAsync(null);
        Assert.Equal(SettingsLinks.Preferences, app.Launcher.Opened.Last());

        // Reloading reads everything back.
        await vm.LoadAsync(force: true);
        Assert.Equal("followers", vm.DefaultVisibility);
        Assert.False(vm.LinkPreviews);
        Assert.Equal("on", vm.ReducedMotion);
    }

    [Fact]
    public async Task Rapid_preference_changes_are_debounced_into_one_save()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<PreferencesSectionViewModel>();
        vm.SaveDelay = TimeSpan.FromMilliseconds(150);

        vm.Autoplay = false;
        vm.ShowRepliesInTimeline = true;
        vm.RememberTimelineTab = true;
        vm.DefaultTimelineTab = "everything";
        await TestApp.Eventually(() => vm.SavedText == "Saved", TimeSpan.FromSeconds(5));

        var patch = Assert.Single(app.State.RequestsTo("PATCH", "/v1/me/settings")).Body();
        Assert.Equal(4, patch.EnumerateObject().Count());
        Assert.Equal("everything", app.Server.Ada.AppSettings["default_timeline_tab"]);
    }

    [Fact]
    public async Task Out_of_range_numbers_are_not_saved()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<PreferencesSectionViewModel>();
        vm.MessageSoftLimit = 50;
        Assert.Contains("100 to 5,000", vm.ErrorMessage);
        vm.MessagesPerPage = 500;
        Assert.Contains("10 to 100", vm.ErrorMessage);
        await vm.FlushAsync();
        Assert.Empty(app.State.RequestsTo("PATCH", "/v1/me/settings"));

        vm.MessageSoftLimit = 1000;
        await vm.FlushAsync();
        Assert.Equal(1000L, app.Server.Ada.AppSettings["message_soft_limit"]);
    }

    [Fact]
    public async Task Default_cross_posting_targets_are_saved_as_integration_ids()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var mastodon = app.SettingsStore().SeedIntegration(app.Server.Ada, "mastodon", "ada", instanceHost: "mastodon.social");
        var vm = await app.SectionAsync<PreferencesSectionViewModel>();
        var option = Assert.Single(vm.SyndicationTargets);
        Assert.Equal("ada (Mastodon)", option.Label);

        option.IsSelected = true;
        await vm.FlushAsync();
        var patch = app.LastRequest("PATCH", "/v1/me/settings").Body();
        Assert.Equal(mastodon.Id, patch.GetProperty("default_syndication_targets")[0].GetString());
    }

    [Fact]
    public async Task Notification_grid_comes_from_the_categories_and_put_sends_every_row()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<NotificationsSectionViewModel>();
        Assert.Equal(NotificationCategories.All.Count, vm.Rows.Count);
        var dig = vm.Rows.Single(r => r.Key == "message.dig");
        Assert.Equal("Digs (grouped)", dig.Label);
        Assert.False(dig.Push);
        Assert.False(vm.Rows.Single(r => r.Key == "account.standing").CanChangeInApp);

        dig.Push = true;
        vm.Rows.Single(r => r.Key == "message.reply").Email = "off";
        await vm.FlushAsync();

        var put = Assert.Single(app.State.RequestsTo("PUT", "/v1/me/notification-preferences")).Body();
        var matrix = put.GetProperty("matrix");
        Assert.Equal(22, matrix.EnumerateObject().Count());
        Assert.True(matrix.GetProperty("message.dig").GetProperty("push").GetBoolean());
        Assert.Equal("off", matrix.GetProperty("message.reply").GetProperty("email").GetString());
        Assert.Equal("immediate", matrix.GetProperty("message.mention").GetProperty("email").GetString());
        Assert.True(app.StateOf(app.Server.Ada).Matrix!["message.dig"].Push);
        Assert.Equal("Saved", vm.SavedText);
    }

    [Fact]
    public async Task Reset_to_defaults_puts_the_published_defaults()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<NotificationsSectionViewModel>();
        foreach (var row in vm.Rows) { row.Push = true; row.Email = "digest"; }
        await vm.FlushAsync();
        Assert.Equal("digest", app.StateOf(app.Server.Ada).Matrix!["social.follow"].Email);

        app.Dialogs.Answer(true);
        await vm.ResetToDefaultsCommand.ExecuteAsync(null);

        var matrix = app.LastRequest("PUT", "/v1/me/notification-preferences").Body().GetProperty("matrix");
        Assert.Equal(22, matrix.EnumerateObject().Count());
        foreach (var c in NotificationCategories.All)
        {
            var row = matrix.GetProperty(c.Key);
            Assert.Equal(c.Push, row.GetProperty("push").GetBoolean());
            Assert.Equal(c.Email, row.GetProperty("email").GetString());
            Assert.Equal(c.InApp, row.GetProperty("in_app").GetBoolean());
        }
        Assert.Equal("off", vm.Rows.Single(r => r.Key == "social.follow").Email);
    }

    [Fact]
    public async Task Pause_quiet_hours_and_digest_hour_are_settings()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<NotificationsSectionViewModel>();
        Assert.False(vm.IsPaused);
        Assert.False(vm.QuietHoursEnabled);
        Assert.Equal(8, vm.DigestHour);

        await vm.PauseForHoursCommand.ExecuteAsync("8");
        Assert.True(vm.IsPaused);
        Assert.Contains("paused until", vm.PauseText);
        var paused = DateTimeOffset.Parse((string)app.Server.Ada.AppSettings["push_paused_until"]!);
        Assert.InRange((paused - DateTimeOffset.UtcNow).TotalHours, 7.9, 8.1);

        await vm.ResumePushCommand.ExecuteAsync(null);
        Assert.False(vm.IsPaused);
        Assert.False(app.Server.Ada.AppSettings.ContainsKey("push_paused_until"));
        Assert.Contains("\"push_paused_until\":null", app.LastRequest("PATCH", "/v1/me/settings").Body);

        vm.QuietStart = new TimeSpan(21, 30, 0);
        vm.QuietHoursEnabled = true;
        await vm.WhenSavedAsync();
        var quiet = app.LastRequest("PATCH", "/v1/me/settings").Body().GetProperty("notification_quiet_hours");
        Assert.True(quiet.GetProperty("enabled").GetBoolean());
        Assert.Equal("21:30", quiet.GetProperty("start").GetString());
        Assert.Equal("07:00", quiet.GetProperty("end").GetString());

        vm.DigestHour = 18;
        await vm.WhenSavedAsync();
        Assert.Equal(18L, app.Server.Ada.AppSettings["digest_hour"]);

        await vm.LoadAsync(force: true);
        Assert.True(vm.QuietHoursEnabled);
        Assert.Equal(new TimeSpan(21, 30, 0), vm.QuietStart);
        Assert.Equal(18, vm.DigestHour);
    }

    [Fact]
    public async Task Client_only_options_are_kept_on_this_pc()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<NotificationsSectionViewModel>();
        var prefs = app.Get<IAppPreferences>();
        Assert.False(vm.KeepRunningInNotificationArea);
        Assert.False(vm.StartWithWindows);

        vm.KeepRunningInNotificationArea = true;
        vm.StartWithWindows = true;
        Assert.True(prefs.KeepRunningInNotificationArea);
        Assert.True(prefs.StartWithWindows);
        Assert.Empty(app.State.RequestsTo("PATCH", "/v1/me/settings"));
    }

    [Fact]
    public async Task Local_toast_policy_honours_the_push_column_pause_and_quiet_hours()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var policy = app.Get<LocalToastPolicy>();
        var denver = LocalToastPolicy.TimeZoneFor(app.Session.Settings);
        DateTimeOffset At(int hour, int minute = 0)
        {
            var local = new DateTime(2026, 12, 18, hour, minute, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, denver.GetUtcOffset(local));
        }

        // Defaults before the matrix is loaded: mentions push, digs don't.
        Assert.True(policy.ShouldShow("message.mention", At(12)));
        Assert.False(policy.ShouldShow("message.dig", At(12)));
        Assert.True(policy.ShouldShow("mention", At(12))); // notification type alias
        Assert.True(policy.ShouldShow("something.new", At(12))); // unknown types are generic

        var vm = await app.SectionAsync<NotificationsSectionViewModel>();
        vm.Rows.Single(r => r.Key == "message.mention").Push = false;
        vm.Rows.Single(r => r.Key == "message.dig").Push = true;
        await vm.FlushAsync();
        Assert.False(policy.ShouldShow("message.mention", At(12)));
        Assert.True(policy.ShouldShow("message.dig", At(12)));

        await vm.PauseForHoursCommand.ExecuteAsync("1");
        Assert.False(policy.ShouldShow("message.dig", DateTimeOffset.UtcNow));
        Assert.True(policy.ShouldShow("message.dig", DateTimeOffset.UtcNow.AddHours(2)));
        await vm.ResumePushCommand.ExecuteAsync(null);

        vm.QuietHoursEnabled = true; // 22:00–07:00, account time zone
        await vm.WhenSavedAsync();
        Assert.False(policy.ShouldShow("message.dig", At(23, 30)));
        Assert.False(policy.ShouldShow("message.dig", At(6, 59)));
        Assert.True(policy.ShouldShow("message.dig", At(7, 0)));
        Assert.True(policy.ShouldShow("message.dig", At(21, 59)));
    }

    [Fact]
    public async Task Local_toast_policy_loads_the_matrix_on_demand()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        app.StateOf(app.Server.Ada).Matrix = new() { ["social.follow"] = new() { InApp = true, Push = false, Email = "off" } };
        var policy = app.Get<LocalToastPolicy>();
        Assert.True(policy.ShouldShow("social.follow", DateTimeOffset.UtcNow)); // default until loaded
        await policy.EnsureLoadedAsync();
        Assert.False(policy.ShouldShow("social.follow", DateTimeOffset.UtcNow));
    }
}
