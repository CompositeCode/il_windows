using InterlinedList.E2E.Support;
using InterlinedList.FakeServer.Endpoints;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.E2E.Social;

public sealed class NotificationTests
{
    private static void Seed(TestApp app)
    {
        var s = app.Server;
        s.AddNotification(s.Ada, "social.follow", "Grace Hopper followed you", "/@grace", s.Grace);
        s.AddNotification(s.Ada, "message.reply", "Grace replied to you", "/@grace/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0", s.Grace);
        s.AddNotification(s.Ada, "share.granted", "Grace shared Groceries with you", "/lists/l_01JABCDEFGHJKMNPQRSTVWXYZ0", s.Grace);
    }

    [Fact]
    public async Task Inbox_lists_newest_first_and_filters_by_state_and_category()
    {
        await using var app = await TestApp.StartAsync();
        Seed(app);
        await app.SignInAsync(realtime: false);
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);

        Assert.Equal(["Grace shared Groceries with you", "Grace replied to you", "Grace Hopper followed you"], vm.Items.Select(i => i.Title).ToArray());
        var follow = vm.Items[2];
        Assert.Equal("New follower", follow.CategoryLabel);
        Assert.Equal("Grace Hopper", follow.ActorsText);
        Assert.True(follow.IsUnread);
        Assert.Equal(3, app.Get<Badges>().UnreadNotifications);

        vm.CategoryFilter = "message.reply";
        await TestApp.Eventually(() => vm.Items.Count == 1 && !vm.IsBusy);
        Assert.Equal("Reply", vm.Items[0].CategoryLabel);
        Assert.Contains(app.State.RequestsTo("GET", "/v1/notifications"), r => r.Query.Contains("category=message.reply"));

        vm.CategoryFilter = null;
        await TestApp.Eventually(() => vm.Items.Count == 3 && !vm.IsBusy);
        vm.StateFilter = "read";
        await TestApp.Eventually(() => vm.IsEmpty && !vm.IsBusy);
    }

    [Fact]
    public async Task Mark_read_unread_and_archive_update_the_inbox_and_badge()
    {
        await using var app = await TestApp.StartAsync();
        Seed(app);
        await app.SignInAsync(realtime: false);
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);
        var badges = app.Get<Badges>();

        var item = vm.Items[0];
        await vm.MarkReadCommand.ExecuteAsync(item);
        Assert.Equal("read", item.State);
        Assert.Equal(2, badges.UnreadNotifications);
        Assert.Equal("read", app.State.Social().Notifications.Single(n => n.Id == item.Id).State);

        await vm.MarkUnreadCommand.ExecuteAsync(item);
        Assert.True(item.IsUnread);
        Assert.Equal(3, badges.UnreadNotifications);

        await vm.ArchiveCommand.ExecuteAsync(item);
        Assert.DoesNotContain(item, vm.Items);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal(2, badges.UnreadNotifications);

        vm.StateFilter = "archived";
        await TestApp.Eventually(() => vm.Items.Count == 1 && !vm.IsBusy);
        Assert.Equal(item.Id, vm.Items[0].Id);
        Assert.True(vm.Items[0].IsArchived);
    }

    [Fact]
    public async Task Mark_all_read_clears_the_badge()
    {
        await using var app = await TestApp.StartAsync();
        Seed(app);
        await app.SignInAsync(realtime: false);
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);

        await vm.MarkAllReadCommand.ExecuteAsync(null);
        Assert.All(vm.Items, i => Assert.Equal("read", i.State));
        Assert.Equal(0, app.Get<Badges>().UnreadNotifications);
        Assert.Equal("Marked 3 notifications read.", vm.StatusMessage);
        Assert.All(app.State.Social().Notifications.Where(n => n.UserId == app.Server.Ada.Id), n => Assert.Equal("read", n.State));
    }

    [Fact]
    public async Task Badges_load_when_the_session_starts()
    {
        await using var app = await TestApp.StartAsync();
        Seed(app);
        await app.SignInAsync(realtime: false);
        await TestApp.Eventually(() => app.Get<Badges>().UnreadNotifications == 3, what: "the unread badge");
    }

    [Fact]
    public async Task A_realtime_notification_raises_a_toast_updates_the_badge_and_the_inbox()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);
        Assert.Empty(vm.Items);

        app.Server.AddNotification(app.Server.Ada, "message.mention", "Grace mentioned you", "/@grace/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0", app.Server.Grace);

        await TestApp.Eventually(() => app.Notifier.Toasts.Count == 1, what: "a toast");
        var toast = app.Notifier.Toasts[0];
        Assert.Equal("Grace mentioned you", toast.Title);
        Assert.Equal("Mention", toast.Body);
        Assert.Equal("/@grace/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0", toast.Route);
        await TestApp.Eventually(() => app.Get<Badges>().UnreadNotifications == 1, what: "the badge");
        await TestApp.Eventually(() => vm.Items.Count == 1, what: "the inbox to update");
        Assert.Equal("Grace mentioned you", vm.Items[0].Title);
    }

    [Fact]
    public async Task The_toast_policy_can_suppress_toasts()
    {
        await using var app = await TestApp.StartAsync(s => s.AddSingleton<IToastPolicy>(new DelegateToastPolicy(c => c != "message.dig")));
        await app.SignInAsync();

        app.Server.AddNotification(app.Server.Ada, "message.dig", "Grace dug your post", "/@ada/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0");
        await TestApp.Eventually(() => app.Get<Badges>().UnreadNotifications == 1, what: "the badge");
        app.Server.AddNotification(app.Server.Ada, "message.reply", "Grace replied", "/@ada/m/m_01JABCDEFGHJKMNPQRSTVWXYZ0");
        await TestApp.Eventually(() => app.Notifier.Toasts.Count == 1, what: "the reply toast");
        await TestApp.Eventually(() => app.Get<Badges>().UnreadNotifications == 2, what: "the badge");
        Assert.Equal("Grace replied", Assert.Single(app.Notifier.Toasts).Title);
    }

    [Fact]
    public async Task Opening_a_notification_marks_it_read_and_follows_its_route()
    {
        await using var app = await TestApp.StartAsync();
        Seed(app);
        app.Server.AddNotification(app.Server.Ada, "watch.digest", "Something new", "/blog/introducing-lists");
        await app.SignInAsync(realtime: false);
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);

        var follow = vm.Items.Single(i => i.Category == "social.follow");
        await vm.OpenCommand.ExecuteAsync(follow);
        Assert.Equal(Pages.Profile, app.Navigation.Current);
        Assert.Equal("grace", app.Navigation.CurrentParameter);
        Assert.Equal("read", follow.State);
        Assert.Contains(follow, vm.Items);

        await vm.OpenCommand.ExecuteAsync(vm.Items.Single(i => i.Category == "message.reply"));
        Assert.Equal(Pages.Thread, app.Navigation.Current);

        await vm.OpenCommand.ExecuteAsync(vm.Items.Single(i => i.Category == "watch.digest"));
        Assert.Equal(Pages.BlogPost, app.Navigation.Current);
    }

    [Fact]
    public async Task Unknown_categories_render_as_generic_notifications()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.AddNotification(app.Server.Ada, "future.thing", "Something we added later", "/notifications");
        await app.SignInAsync(realtime: false);
        var vm = app.Get<NotificationsViewModel>();
        await vm.OnNavigatedToAsync(null);

        Assert.Equal("Notification", Assert.Single(vm.Items).CategoryLabel);
    }

    [Fact]
    public async Task Counts_are_refetched_on_catch_up_after_a_reconnect()
    {
        await using var app = await TestApp.StartAsync();
        await app.SignInAsync();
        var badges = app.Get<Badges>();
        await TestApp.Eventually(() => app.State.RequestsTo("GET", "/v1/notifications/unread-count").Any());

        // Notifications created while the socket was down never arrive as events.
        lock (app.State.Gate)
            app.State.Social().Notifications.Add(new FakeServer.Endpoints.Social.FakeNotification
            {
                Id = "nt_missed", UserId = app.Server.Ada.Id, Category = "message.reply", Title = "Missed", Route = "/notifications",
            });
        app.Server.Realtime.DropAll();
        await TestApp.Eventually(() => badges.UnreadNotifications == 1, TimeSpan.FromSeconds(10), "catch-up to refresh the count");
    }

    [Fact]
    public async Task Follow_request_notifications_update_the_follow_request_badge()
    {
        await using var app = await TestApp.StartAsync();
        app.Server.Ada.IsPrivate = true;
        await app.SignInAsync();
        var badges = app.Get<Badges>();
        Assert.Equal(0, badges.FollowRequests);

        lock (app.State.Gate) app.State.Social().FollowRequests.Add((app.Server.Grace.Id, app.Server.Ada.Id));
        app.Server.AddNotification(app.Server.Ada, "social.follow_request", "Grace asked to follow you", "/@grace", app.Server.Grace);

        await TestApp.Eventually(() => badges.FollowRequests == 1, what: "the follow request badge");
    }
}
