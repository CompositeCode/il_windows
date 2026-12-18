using System.Net;
using System.Text;
using System.Text.Json;
using InterlinedList.Core.Errors;

namespace InterlinedList.Realtime.Tests;

public sealed class RealtimeClientTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static string[] SubscribedChannels(FakeTransport t) =>
        t.SentOfType("subscribe").Select(s => s.GetProperty("channel").GetString()!).ToArray();

    // ── Handshake and subscriptions ──

    [Fact]
    public async Task Connects_with_the_appsync_subprotocols_and_connect_ticket()
    {
        await using var h = new RealtimeHarness();
        h.Client.Start();
        await RealtimeHarness.Eventually(() => h.TransportCount == 1 && h.Last.Sent.Count == 1, "connection_init");

        var t = h.Last;
        Assert.Equal(new Uri(RealtimeHarness.WsEndpoint), t.Endpoint);
        Assert.Equal(2, t.Subprotocols.Count);
        Assert.Equal("aws-appsync-event-ws", t.Subprotocols[0]);
        Assert.StartsWith("header-", t.Subprotocols[1]);
        var b64 = t.Subprotocols[1]["header-".Length..];
        Assert.DoesNotContain('=', b64);
        Assert.DoesNotContain('+', b64);
        Assert.DoesNotContain('/', b64);
        var padded = b64.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        using var header = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(padded)));
        Assert.Equal("api.example.test", header.RootElement.GetProperty("host").GetString());
        Assert.Equal("connect-1", header.RootElement.GetProperty("Authorization").GetString());

        Assert.Equal("{\"type\":\"connection_init\"}", Assert.Single(t.Sent));
        Assert.Equal(RealtimeState.Connecting, h.Client.State);
        Assert.Empty(t.SentOfType("subscribe"));
    }

    [Fact]
    public async Task After_the_ack_subscribes_with_wire_names_and_the_ticket()
    {
        await using var h = new RealtimeHarness();
        using var list = h.Client.Track("list/l_01J");
        using var doc = h.Client.Track("doc/doc_9");

        var t = await h.ConnectAsync();

        Assert.Equal(["/user/usr-1", "/feed/usr-1", "/list/l-01J", "/list/l-01J/*", "/doc/doc-9", "/doc/doc-9/*"], SubscribedChannels(t));
        var subs = t.SentOfType("subscribe").ToList();
        Assert.Equal(subs.Count, subs.Select(s => s.GetProperty("id").GetString()).Distinct().Count());
        Assert.All(subs, s =>
        {
            var auth = s.GetProperty("authorization");
            Assert.Equal("api.example.test", auth.GetProperty("host").GetString());
            Assert.Equal("ticket-1", auth.GetProperty("Authorization").GetString());
        });
        var (requested, _) = Assert.Single(h.TicketRequests);
        Assert.Equal(["list/l_01J", "doc/doc_9"], requested);
        Assert.Equal("usr_1", h.Client.UserChannelId);
        Assert.Contains("list/l_01J", h.Client.GrantedChannels);
        Assert.Equal(1, h.ConnectedCount);
        Assert.Equal([RealtimeState.Connecting, RealtimeState.Connected], h.States);
    }

    [Fact]
    public async Task Dispatches_data_events_with_their_channel_type_and_data()
    {
        await using var h = new RealtimeHarness();
        using var list = h.Client.Track("list/l_1");
        var t = await h.ConnectAsync();

        t.Data(t.SubscriptionId("/list/l-1"), new { type = "row.created", id = "ev_1", data = new { row_id = "r_1" } });
        t.Data(t.SubscriptionId("/list/l-1/*"), new { type = "presence", data = new { user = "u_2" } });
        t.Push(JsonSerializer.Serialize(new { type = "data", id = t.SubscriptionId("/feed/usr-1"), @event = new { type = "timeline.new", count = 3 } }));
        await RealtimeHarness.Eventually(() => h.Events.Count == 3, "three events");

        var row = h.Events[0];
        Assert.Equal("list/l_1", row.Channel);
        Assert.Equal("row.created", row.Type);
        Assert.Equal("ev_1", row.Id);
        Assert.Equal("r_1", row.Data.GetProperty("row_id").GetString());
        Assert.Equal("ev_1", row.Raw.GetProperty("id").GetString());

        Assert.Equal(("list/l_1", "presence"), (h.Events[1].Channel, h.Events[1].Type));
        Assert.Null(h.Events[1].Id);

        // An event object (not a string) without `data` passes the whole event as data.
        Assert.Equal(("feed/usr_1", "timeline.new"), (h.Events[2].Channel, h.Events[2].Type));
        Assert.Equal(3, h.Events[2].Data.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Keep_alives_and_unknown_messages_are_ignored_and_a_failing_listener_is_contained()
    {
        await using var h = new RealtimeHarness();
        var thrown = false;
        h.Client.EventReceived += (_, _) =>
        {
            if (!thrown) { thrown = true; throw new InvalidOperationException("listener bug"); }
        };
        var t = await h.ConnectAsync();
        var user = t.SubscriptionId("/user/usr-1");

        t.Push("""{"type":"ka"}""");
        t.Push("""{"type":"something_new"}""");
        t.Push("""{"type":"subscribe_error","id":"s1","errors":[{"errorType":"Unauthorized"}]}""");
        t.Data(user, new { type = "notification.created", data = new { id = "n_1" } });
        t.Data(user, new { type = "notification.unread_count", data = new { count = 2 } });
        await RealtimeHarness.Eventually(() => h.Events.Count == 2, "events after the failing listener");

        Assert.Equal(1, h.TransportCount);
        Assert.Equal(RealtimeState.Connected, h.Client.State);
    }

    // ── Ticket refresh ──

    [Fact]
    public async Task Refreshes_the_ticket_20_seconds_before_expiry_without_reconnecting()
    {
        await using var h = new RealtimeHarness();
        using var list = h.Client.Track("list/l_1");
        await h.ConnectAsync();
        var ackAt = h.Time.GetUtcNow();

        await h.AdvanceUntil(() => h.TicketRequests.Count == 2, "a ticket refresh", Second, TimeSpan.FromSeconds(60));

        var refreshAt = h.TicketRequests.Last().At;
        Assert.InRange(refreshAt - ackAt, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(41));
        Assert.Equal(["list/l_1"], h.TicketRequests.Last().Requested);
        Assert.Equal(1, h.TransportCount);
        Assert.Equal(1, h.ConnectedCount);

        // …and keeps refreshing on the new ticket's schedule.
        await h.AdvanceUntil(() => h.TicketRequests.Count == 3, "a second refresh", Second, TimeSpan.FromSeconds(60));
        Assert.InRange(h.TicketRequests.Last().At - refreshAt, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(41));
        Assert.Equal(1, h.TransportCount);
    }

    [Fact]
    public async Task A_failed_refresh_is_retried_about_ten_seconds_later()
    {
        await using var h = new RealtimeHarness();
        await h.ConnectAsync();
        h.TicketErrors.Enqueue(new ApiException(HttpStatusCode.ServiceUnavailable, "http_503", "Busy"));

        await h.AdvanceUntil(() => h.TicketRequests.Count == 2, "the failed refresh", Second, TimeSpan.FromSeconds(60));
        var failedAt = h.TicketRequests.Last().At;
        await h.AdvanceUntil(() => h.TicketRequests.Count == 3, "the retry", Second, TimeSpan.FromSeconds(30));

        Assert.InRange(h.TicketRequests.Last().At - failedAt, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(11));
        Assert.Equal(1, h.TransportCount);
        Assert.Equal(RealtimeState.Connected, h.Client.State);
    }

    [Fact]
    public async Task A_refused_refresh_ends_realtime()
    {
        await using var h = new RealtimeHarness();
        await h.ConnectAsync();
        h.TicketErrors.Enqueue(new ApiException(HttpStatusCode.Forbidden, ErrorCodes.StandingSuspended, "Suspended"));

        await h.AdvanceUntil(() => h.Ended.Count == 1, "realtime to end", Second, TimeSpan.FromSeconds(60));

        Assert.Equal(("standing_suspended", "all"), (h.Ended[0].Reason, h.Ended[0].Scope));
        await RealtimeHarness.Eventually(() => h.Last.Disposed, "the socket to close");
        await h.Advance(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(5));
        Assert.Equal(1, h.TransportCount);
        Assert.Equal(RealtimeState.Ended, h.Client.State);
    }

    // ── Keep-alive, reconnect and backoff ──

    [Fact]
    public async Task Reconnects_when_keep_alives_stop()
    {
        await using var h = new RealtimeHarness();
        var first = await h.ConnectAsync(connectionTimeoutMs: 10_000);
        var user = first.SubscriptionId("/user/usr-1");

        // A keep-alive (then an event, so we know both were read) pushes the deadline out.
        await h.Advance(TimeSpan.FromSeconds(8), Second);
        first.Push("""{"type":"ka"}""");
        first.Data(user, new { type = "devices.changed" });
        await RealtimeHarness.Eventually(() => h.Events.Count == 1, "the event after ka");
        await h.Advance(TimeSpan.FromSeconds(7), Second);
        Assert.Equal(1, h.TransportCount);

        // Then silence: the client gives up on the socket and reconnects with a fresh ticket.
        await h.AdvanceUntil(() => h.TransportCount == 2, "a reconnect", TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(15));
        Assert.True(first.Disposed);
        Assert.Equal(2, h.TicketRequests.Count);
        await h.ConnectAsync(expectedTransports: 2);
        Assert.Equal(2, h.ConnectedCount);
        Assert.Contains(RealtimeState.Reconnecting, h.States);
    }

    [Fact]
    public async Task Gives_up_on_a_socket_that_never_acknowledges()
    {
        await using var h = new RealtimeHarness();
        h.Client.Start();
        await RealtimeHarness.Eventually(() => h.TransportCount == 1 && h.Last.Sent.Count == 1, "connection_init");
        var startedAt = h.Time.GetUtcNow();

        await h.AdvanceUntil(() => h.Last.Disposed, "the unacknowledged socket to close", Second, TimeSpan.FromSeconds(20));

        Assert.InRange(h.Time.GetUtcNow() - startedAt, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(17));
    }

    [Fact]
    public async Task Backs_off_from_half_a_second_doubling_and_stops_after_six_failed_handshakes()
    {
        await using var h = new RealtimeHarness { OnTransport = t => t.Close() };
        h.Client.Start();

        await h.AdvanceUntil(() => h.TransportCount == 6, "six attempts", TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(40));
        List<FakeTransport> attempts;
        lock (h.Transports) attempts = h.Transports.ToList();
        for (var i = 1; i < attempts.Count; i++)
        {
            var gap = attempts[i].CreatedAt - attempts[i - 1].CreatedAt;
            var min = TimeSpan.FromMilliseconds(500 * Math.Pow(2, i - 1));
            Assert.InRange(gap, min, min * 1.5 + TimeSpan.FromMilliseconds(300));
        }

        // No more attempts until something (resume, network change) asks for one.
        await h.Advance(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(10));
        Assert.Equal(6, h.TransportCount);
        Assert.Equal(RealtimeState.Reconnecting, h.Client.State);

        h.OnTransport = null;
        h.Client.ForceReconnect();
        await h.ConnectAsync(expectedTransports: 7);
    }

    [Fact]
    public async Task Backoff_resets_after_every_acknowledged_connection()
    {
        await using var h = new RealtimeHarness();
        await h.ConnectAsync();

        // More drops of good connections than the handshake-failure limit: it always comes back quickly.
        for (var n = 2; n <= 8; n++)
        {
            var dropped = h.Last;
            var droppedAt = h.Time.GetUtcNow();
            dropped.Close();
            await RealtimeHarness.Eventually(() => dropped.Disposed, "the dropped socket to be released");
            await h.AdvanceUntil(() => h.TransportCount == n, "reconnect " + n, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5));
            Assert.InRange(h.Last.CreatedAt - droppedAt, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1050));
            await h.ConnectAsync(expectedTransports: n);
        }
        Assert.Equal(8, h.ConnectedCount);
    }

    [Fact]
    public async Task A_server_error_message_drops_the_socket()
    {
        await using var h = new RealtimeHarness();
        var t = await h.ConnectAsync();
        t.Push("""{"type":"error","errors":[{"errorType":"InternalFailure"}]}""");
        await RealtimeHarness.Eventually(() => t.Disposed, "the socket to close");
        await h.AdvanceUntil(() => h.TransportCount == 2, "a reconnect", TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Force_reconnect_closes_the_socket_and_reconnects_with_a_new_ticket()
    {
        await using var h = new RealtimeHarness();
        var first = await h.ConnectAsync();

        h.Client.ForceReconnect();

        await RealtimeHarness.Eventually(() => first.Disposed, "the old socket to close");
        await h.AdvanceUntil(() => h.TransportCount == 2, "a new socket", TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        var second = await h.ConnectAsync(expectedTransports: 2);
        Assert.Equal(2, h.TicketRequests.Count);
        Assert.Equal(2, h.ConnectedCount);
        Assert.Contains("ticket-2", second.Sent.Last());
    }

    [Fact]
    public async Task Ticket_network_errors_are_retried()
    {
        await using var h = new RealtimeHarness();
        h.TicketErrors.Enqueue(new ApiException(0, ErrorCodes.Network, "offline"));
        h.Client.Start();
        await RealtimeHarness.Eventually(() => h.TicketRequests.Count == 1, "the first ticket request");
        Assert.Equal(0, h.TransportCount);

        await h.AdvanceUntil(() => h.TransportCount == 1, "a retry", TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        await h.ConnectAsync();
        Assert.Empty(h.Ended);
    }

    // ── Tracking channels ──

    [Fact]
    public async Task Tracking_a_new_channel_refreshes_the_ticket_and_subscribes_without_reconnecting()
    {
        await using var h = new RealtimeHarness();
        var t = await h.ConnectAsync();

        var tracking = h.Client.Track("doc/doc_7");

        await RealtimeHarness.Eventually(() => SubscribedChannels(t).Contains("/doc/doc-7/*"), "the new subscriptions");
        Assert.Equal(2, h.TicketRequests.Count);
        Assert.Equal(["doc/doc_7"], h.TicketRequests.Last().Requested);
        Assert.Contains("/doc/doc-7", SubscribedChannels(t));
        Assert.Contains("ticket-2", t.Sent.Last());
        Assert.Equal(1, h.TransportCount);

        // Tracking it again (another window) or re-tracking after release asks for nothing new.
        using (h.Client.Track("doc/doc_7")) { }
        tracking.Dispose();
        tracking.Dispose();
        using (h.Client.Track("doc/doc_7"))
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Equal(2, h.TicketRequests.Count);
        Assert.Single(SubscribedChannels(t), c => c == "/doc/doc-7");
    }

    [Fact]
    public async Task Messages_on_screen_are_subscribed_through_the_msg_wildcard_grant()
    {
        await using var h = new RealtimeHarness();
        using var before = h.Client.Track("msg/m_01");
        var t = await h.ConnectAsync();
        Assert.Contains("/msg/m-01", SubscribedChannels(t));
        Assert.DoesNotContain("/msg/*", SubscribedChannels(t));
        // Message channels don't use up the ticket's 50 requested channels.
        Assert.Empty(Assert.Single(h.TicketRequests).Requested);

        using var after = h.Client.Track("msg/m_02");
        await RealtimeHarness.Eventually(() => SubscribedChannels(t).Contains("/msg/m-02"), "the new message channel");
        Assert.Single(h.TicketRequests); // granted by msg/*, so no new ticket

        t.Data(t.SubscriptionId("/msg/m-02"), new { type = "reply.created", data = new { message_id = "m_03" } });
        await RealtimeHarness.Eventually(() => h.Events.Count == 1, "the reply event");
        Assert.Equal(("msg/m_02", "reply.created"), (h.Events[0].Channel, h.Events[0].Type));
    }

    [Fact]
    public async Task A_channel_the_server_withholds_is_not_subscribed()
    {
        await using var h = new RealtimeHarness();
        var t = await h.ConnectAsync();
        using var denied = h.Client.Track("list/l_denied");
        await RealtimeHarness.Eventually(() => h.TicketRequests.Count == 2, "the ticket request");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(SubscribedChannels(t), c => c.Contains("denied"));
        Assert.DoesNotContain("list/l_denied", h.Client.GrantedChannels);
    }

    [Fact]
    public async Task Tracking_before_the_ack_waits_for_it()
    {
        await using var h = new RealtimeHarness();
        h.Client.Start();
        await RealtimeHarness.Eventually(() => h.TransportCount == 1 && h.Last.Sent.Count == 1, "connection_init");
        using var list = h.Client.Track("list/l_5");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Single(h.Last.Sent);

        var t = h.Last;
        t.Ack();
        await RealtimeHarness.Eventually(() => SubscribedChannels(t).Contains("/list/l-5"), "the tracked channel after the ack");
        Assert.Equal(1, h.TransportCount);
    }

    // ── Session end ──

    [Fact]
    public async Task Session_revoked_ends_realtime_and_stops_reconnecting()
    {
        await using var h = new RealtimeHarness();
        var t = await h.ConnectAsync();

        t.Data(t.SubscriptionId("/user/usr-1"), new { type = "session.revoked", data = new { reason = "lapsed", scope = "devices" } });

        await RealtimeHarness.Eventually(() => h.Ended.Count == 1, "session end");
        Assert.Equal(("lapsed", "devices"), (h.Ended[0].Reason, h.Ended[0].Scope));
        await RealtimeHarness.Eventually(() => t.Disposed, "the socket to close");
        Assert.Equal(RealtimeState.Ended, h.Client.State);
        Assert.Empty(h.Events);

        await h.Advance(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));
        Assert.Equal(1, h.TransportCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unauthenticated")]
    [InlineData(HttpStatusCode.Forbidden, "standing_suspended")]
    public async Task A_refused_ticket_ends_realtime_before_connecting(HttpStatusCode status, string code)
    {
        await using var h = new RealtimeHarness();
        h.TicketErrors.Enqueue(new ApiException(status, code, "No."));

        h.Client.Start();

        await RealtimeHarness.Eventually(() => h.Ended.Count == 1, "session end");
        Assert.Equal((code, "all"), (h.Ended[0].Reason, h.Ended[0].Scope));
        Assert.Equal(RealtimeState.Ended, h.Client.State);
        await h.Advance(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5));
        Assert.Equal(0, h.TransportCount);
        Assert.Single(h.TicketRequests);
    }

    // ── Publishing ──

    [Fact]
    public async Task Publishes_only_while_connected_and_only_to_allowed_channels()
    {
        await using var h = new RealtimeHarness();
        using var list = h.Client.Track("list/l_1");
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await h.Client.PublishAsync("list/l_1/presence", new { }, ct));

        var t = await h.ConnectAsync();

        Assert.True(await h.Client.PublishAsync("list/l_1/presence", new { State = "viewing", RowId = "r_1" }, ct));
        Assert.False(await h.Client.PublishAsync("list/l_2/presence", new { }, ct));
        Assert.False(await h.Client.PublishAsync("user/usr_1", new { }, ct));
        Assert.True(await h.Client.PublishAsync("list/l_1/presence", "{\"left\":true}", ct));

        var published = t.SentOfType("publish").ToList();
        Assert.Equal(2, published.Count);
        Assert.Equal("/list/l-1/presence", published[0].GetProperty("channel").GetString());
        Assert.Equal("{\"state\":\"viewing\",\"row_id\":\"r_1\"}", published[0].GetProperty("events")[0].GetString());
        Assert.Equal("{\"left\":true}", published[1].GetProperty("events")[0].GetString());
        Assert.Equal("ticket-1", published[0].GetProperty("authorization").GetProperty("Authorization").GetString());
        Assert.Equal("api.example.test", published[0].GetProperty("authorization").GetProperty("host").GetString());
        Assert.Contains("list/l_1/presence", h.Client.PublishableChannels);
    }

    [Fact]
    public async Task Caps_publishes_at_120_a_minute()
    {
        await using var h = new RealtimeHarness();
        using var doc = h.Client.Track("doc/d_1");
        var ct = TestContext.Current.CancellationToken;
        await h.ConnectAsync();

        for (var i = 0; i < RealtimeClient.PublishesPerMinute; i++)
            Assert.True(await h.Client.PublishAsync("doc/d_1/awareness", new { i }, ct));
        Assert.False(await h.Client.PublishAsync("doc/d_1/awareness", new { i = 120 }, ct));

        await h.Advance(TimeSpan.FromSeconds(61), Second);
        Assert.True(await h.Client.PublishAsync("doc/d_1/awareness", new { i = 121 }, ct));
    }

    // ── Lifecycle and names ──

    [Fact]
    public async Task Stop_closes_the_socket()
    {
        var h = new RealtimeHarness();
        var t = await h.ConnectAsync();
        h.Client.Start(); // already running: no second loop

        await h.Client.StopAsync();

        Assert.True(t.Disposed);
        Assert.Equal(RealtimeState.Stopped, h.Client.State);
        Assert.Equal(1, h.TransportCount);
        await h.Client.StopAsync(); // idempotent
        await h.DisposeAsync();
    }

    [Theory]
    [InlineData("list/l_01J", "/list/l-01J")]
    [InlineData("/doc/doc_1/awareness", "/doc/doc-1/awareness")]
    [InlineData("user/usr_ab_cd", "/user/usr-ab-cd")]
    [InlineData("msg/*", "/msg/*")]
    public void Wire_names(string channel, string wire)
    {
        Assert.Equal(wire, RealtimeClient.WireName(channel));
        Assert.Equal(channel.TrimStart('/'), RealtimeClient.FromWireName(wire));
    }
}
