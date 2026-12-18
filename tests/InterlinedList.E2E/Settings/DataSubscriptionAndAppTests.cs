using System.Text;
using InterlinedList.E2E.Support;
using InterlinedList.Presentation.AccountSettings;
using InterlinedList.Presentation.Services;

namespace InterlinedList.E2E.SettingsTests;

public sealed class DataSubscriptionAndAppTests
{
    [Fact]
    public async Task Export_shows_counts_starts_tracks_and_downloads()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<DataSectionViewModel>();
        Assert.Equal(3, vm.ExportKinds.Single(k => k.Key == "messages").Count);
        Assert.Equal("List rows (10)", vm.ExportKinds.Single(k => k.Key == "list_rows").Display);
        Assert.False(vm.CanStartExport);

        vm.ExportKinds.Single(k => k.Key == "messages").IsSelected = true;
        vm.ExportKinds.Single(k => k.Key == "documents").IsSelected = true;
        vm.Format = "md";
        vm.Scope = "all";
        vm.IncludePlatformBundle = true;
        Assert.True(vm.CanStartExport);
        await vm.StartExportCommand.ExecuteAsync(null);

        var body = app.LastRequest("POST", "/v1/exports").Body();
        Assert.Equal("md", body.GetProperty("format").GetString());
        Assert.Equal("all", body.GetProperty("scope").GetString());
        Assert.True(body.GetProperty("include_platform_bundle").GetBoolean());
        Assert.NotNull(app.LastRequest("POST", "/v1/exports").Headers["Idempotency-Key"]);

        await TestApp.Eventually(() => vm.ActiveExportId is null, TimeSpan.FromSeconds(10));
        Assert.Equal("Your export is ready to download.", vm.ExportStatus);
        Assert.Contains(app.Notifier.Toasts, t => t.Title == "Your export is ready");
        var export = Assert.Single(vm.Exports);
        Assert.True(export.IsReady);

        await vm.GetLinkCommand.ExecuteAsync(export);
        Assert.Contains("/fake-download/", app.Clipboard.Text);

        await vm.DownloadCommand.ExecuteAsync(export);
        Assert.Null(vm.ErrorMessage);
        var saved = Assert.Single(app.Files.Saved);
        Assert.StartsWith("interlinedlist-export-", saved.Key);
        Assert.Equal("export " + export.Id, Encoding.UTF8.GetString(saved.Value));
    }

    [Fact]
    public async Task Markdown_is_not_offered_for_follows_or_bookmarks()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<DataSectionViewModel>();
        vm.Format = "md";
        vm.ExportKinds.Single(k => k.Key == "follows").IsSelected = true;
        Assert.False(vm.IsMarkdownAllowed);
        Assert.Equal("json", vm.Format); // switched away from Markdown

        vm.Format = "md";
        Assert.False(vm.CanStartExport);
        await vm.StartExportCommand.ExecuteAsync(null);
        Assert.Contains("Markdown isn't available", vm.ErrorMessage);
        Assert.Empty(app.State.RequestsTo("POST", "/v1/exports"));

        vm.ExportKinds.Single(k => k.Key == "follows").IsSelected = false;
        Assert.True(vm.IsMarkdownAllowed);
    }

    [Fact]
    public async Task Import_a_csv_uploads_for_import_and_reports_the_result()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        string? imported = null;
        app.State.ImportHandler = (_, kind, mediaId) => imported = kind + ":" + mediaId;
        var vm = await app.SectionAsync<DataSectionViewModel>();

        app.Files.QueueFile("books.txt", Encoding.UTF8.GetBytes("title\nDune\n"));
        await vm.ImportCommand.ExecuteAsync(DataSectionViewModel.ImportKinds[0]);
        Assert.Contains(".csv", vm.ErrorMessage);

        app.Files.QueueFile("books.csv", Encoding.UTF8.GetBytes("title,author\nDune,Herbert\n"));
        await vm.ImportCommand.ExecuteAsync(DataSectionViewModel.ImportKinds.Single(k => k.Kind == "list_csv"));

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Import finished: your new list is in Lists.", vm.ImportStatus);
        Assert.False(vm.IsImporting);
        Assert.Contains("\"purpose\":\"import\"", app.LastRequest("POST", "/v1/media/uploads").Body);
        var start = app.LastRequest("POST", "/v1/imports").Body();
        Assert.Equal("list_csv", start.GetProperty("kind").GetString());
        Assert.StartsWith("list_csv:md_", imported);
    }

    [Fact]
    public async Task Free_plan_shows_meters_and_upgrade_rereads_the_plan_on_activation()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        var vm = await app.SectionAsync<SubscriptionSectionViewModel>();
        Assert.True(vm.IsFree);
        Assert.Equal("Free", vm.PlanLabel);
        Assert.Equal(["Lists", "Documents", "Scheduled messages"], vm.Meters.Select(m => m.Label).ToArray());
        Assert.Equal("0 of 1", vm.Meters[0].Text);
        Assert.Equal("AI features are part of Standard.", vm.AiText);

        await vm.UpgradeCommand.ExecuteAsync(null);
        Assert.Equal("https://interlinedlist.com/upgrade", app.Launcher.Opened.Last().ToString());
        Assert.True(vm.AwaitingUpgrade);

        app.Server.Ada.Plan = "standard"; // paid in the browser
        await app.Get<SettingsViewModel>().RefreshOnActivateAsync();
        Assert.True(vm.IsStandard);
        Assert.False(vm.AwaitingUpgrade);
        Assert.Empty(vm.Meters);
        Assert.Equal("standard", app.Session.Plan?.Plan);
        Assert.True(app.Session.Gate.Can("use_ai"));
    }

    [Fact]
    public async Task Standard_shows_renewal_and_manage_billing_opens_the_portal()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.Plan = "standard";
        await app.SignInAsync(realtime: false);
        var vm = await app.SectionAsync<SubscriptionSectionViewModel>();
        Assert.Equal("Standard", vm.PlanLabel);
        Assert.StartsWith("Renews on", vm.RenewalText);
        Assert.True(vm.CanManageBilling);
        Assert.Contains("AI actions left today", vm.AiText);

        await vm.ManageBillingCommand.ExecuteAsync(null);
        Assert.Equal("billing.substratalapps.com", app.Launcher.Opened.Last().Host);
        Assert.Contains(SettingsLinks.BillingReturn, app.LastRequest("POST", "/v1/me/subscription/portal").Body);
    }

    [Fact]
    public async Task Subscription_still_shows_the_plan_when_billing_needs_a_new_sign_in()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        app.SettingsStore().EndPlatformSession(app.Server.Ada);
        var vm = await app.SectionAsync<SubscriptionSectionViewModel>();
        Assert.Equal("Free", vm.PlanLabel);
        Assert.Equal(3, vm.Meters.Count);
        Assert.True(vm.NeedsSignInAgain);
        Assert.Equal("Sign in again to see billing details.", vm.StatusMessage);
    }

    [Fact]
    public async Task Organization_provided_standard_is_labelled()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.Plan = "standard";
        app.StateOf(app.Server.Ada).OrganizationProvided = true;
        await app.SignInAsync(realtime: false);
        var vm = await app.SectionAsync<SubscriptionSectionViewModel>();
        Assert.Equal("Standard (provided by your organization)", vm.PlanLabel);
        Assert.False(vm.CanManageBilling);
    }

    [Fact]
    public async Task App_section_clears_cache_and_signs_out_everything_removing_local_data()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync(realtime: false);
        await app.SignInAsync("grace@example.com", realtime: false);
        var vm = app.Get<AppSectionViewModel>();
        var maintenance = (HeadlessAppMaintenance)app.Get<IAppMaintenance>();
        Assert.Contains(vm.Version, vm.AboutText);

        app.Dialogs.Answer(true);
        await vm.ClearCacheCommand.ExecuteAsync(null);
        Assert.Equal(1, maintenance.CacheClears);
        await vm.OpenLogsFolderCommand.ExecuteAsync(null);
        Assert.Equal(1, maintenance.LogsOpened);

        app.Dialogs.Answer(true);
        await vm.SignOutAllAndRemoveDataCommand.ExecuteAsync(null);
        Assert.Empty(app.Session.Sessions.Accounts);
        Assert.Null(app.Session.Account);
        Assert.Equal(2, app.State.RequestsTo("POST", "/v1/auth/logout").Count());
        Assert.Equal(1, maintenance.LocalDataRemovals);
        Assert.Equal(Pages.SignIn, app.Navigation.Current);
    }

    [Fact]
    public async Task Settings_links_open_the_matching_section()
    {
        await using var app = await SettingsTestSupport.StartSignedInAsync();
        Assert.True(await app.Get<LinkNavigator>().TryOpenAsync("https://interlinedlist.com/settings/notifications"));
        Assert.Equal(Pages.Settings, app.Navigation.Current);
        Assert.Equal("notifications", app.Navigation.CurrentParameter);

        var settings = app.Get<SettingsViewModel>();
        await settings.OnNavigatedToAsync(app.Navigation.CurrentParameter);
        Assert.Equal("notifications", settings.SelectedSection.Key);
        await TestApp.Eventually(() => settings.Notifications.IsLoaded);

        Assert.Equal("privacy", settings.Find("privacy-safety")?.Key);
        Assert.Equal("developer", settings.Find("tokens")?.Key);
        Assert.Equal("profile", settings.Find(null)?.Key);
        settings.SelectSectionCommand.Execute("data");
        Assert.Equal("data", settings.SelectedSection.Key);
        Assert.Equal(10, settings.Sections.Count);
    }
}
