using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Http;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Tests;

public sealed class ApiClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Thing(string Id, string DisplayName);

    // ── Error envelope ──

    [Fact]
    public async Task Maps_the_error_envelope_with_field_details()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.UnprocessableEntity,
            """{"error":{"code":"validation_failed","message":"Check the highlighted fields.","details":{"fields":{"title":"Too long."}}}}""",
            r => r.Headers.Add("X-Request-Id", "req_123")));
        h.SignIn();

        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.PostAsync<JsonElement>("/v1/lists", new { title = "x" }, ct: Ct));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, e.Status);
        Assert.Equal(ErrorCodes.ValidationFailed, e.Code);
        Assert.Equal("Check the highlighted fields.", e.Message);
        Assert.Equal("Too long.", e.FieldErrors["title"]);
        Assert.Equal("req_123", e.RequestId);
        Assert.Null(e.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not_found")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.BadGateway, "http_502")]
    public async Task Without_an_envelope_the_code_comes_from_the_status(HttpStatusCode status, string code)
    {
        var h = new Harness(_ => new HttpResponseMessage(status) { Content = new StringContent("<html>upstream</html>") });
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.Equal(code, e.Code);
        Assert.Equal($"Something went wrong ({(int)status}).", e.Message);
    }

    [Fact]
    public async Task Reads_retry_after_from_the_header()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.TooManyRequests,
            """{"error":{"code":"rate_limited","message":"Slow down.","details":{"retry_after":99}}}""",
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30))));
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.Equal(ErrorCodes.RateLimited, e.Code);
        Assert.Equal(TimeSpan.FromSeconds(30), e.RetryAfter);
    }

    [Fact]
    public async Task Reads_retry_after_as_a_date()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(2);
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.ServiceUnavailable, "{}",
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(at)));
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.InRange(e.RetryAfter!.Value, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(121));
    }

    [Fact]
    public async Task Falls_back_to_retry_after_in_details()
    {
        var h = new Harness(_ => FakeHandler.Error(HttpStatusCode.TooManyRequests, "rate_limited", details: """{"retry_after":12.5}"""));
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.Equal(TimeSpan.FromSeconds(12.5), e.RetryAfter);
        Assert.Equal(12.5, e.Details!.Value.GetProperty("retry_after").GetDouble());
    }

    [Fact]
    public async Task Network_failures_become_network_errors()
    {
        var h = new Harness((_, _) => throw new HttpRequestException("No such host"));
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.Equal(ErrorCodes.Network, e.Code);
        Assert.Equal((HttpStatusCode)0, e.Status);
    }

    [Fact]
    public async Task Timeouts_become_network_errors()
    {
        var h = new Harness((_, _) => throw new TaskCanceledException("timeout"));
        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: Ct));
        Assert.Equal(ErrorCodes.Network, e.Code);
        Assert.Equal(HttpStatusCode.RequestTimeout, e.Status);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_a_network_error()
    {
        using var cts = new CancellationTokenSource();
        var h = new Harness(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Api.GetAsync<JsonElement>("/v1/x", ct: cts.Token));
    }

    // ── Requests ──

    [Fact]
    public async Task Sends_bearer_user_agent_conditional_and_idempotency_headers()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, """{"id":"r_1","display_name":"Row"}"""));
        h.SignIn(access: "ilt_abc");

        var thing = await h.Api.PatchAsync<Thing>("/v1/lists/l_1/rows/r_1", new { DisplayName = "Row" },
            new RequestOptions { IfMatch = "W/\"4\"", IdempotencyKey = "idem-1", Headers = new Dictionary<string, string> { ["X-Extra"] = "1" } }, Ct);

        Assert.Equal(new Thing("r_1", "Row"), thing);
        var r = Assert.Single(h.Handler.Requests);
        Assert.Equal(HttpMethod.Patch, r.Method);
        Assert.Equal("https://api.test/v1/lists/l_1/rows/r_1", r.Uri.ToString());
        Assert.Equal("ilt_abc", r.Bearer);
        Assert.Equal("W/\"4\"", r.Header("If-Match"));
        Assert.Equal("idem-1", r.Header("Idempotency-Key"));
        Assert.Equal("1", r.Header("X-Extra"));
        Assert.Equal("InterlinedList-Windows-Tests/1.0", r.Header("User-Agent"));
        Assert.Equal("application/json", r.Header("Accept"));
        Assert.StartsWith("application/json", r.Header("Content-Type"));
        Assert.Equal("{\"display_name\":\"Row\"}", r.Body);
    }

    [Fact]
    public async Task Anonymous_requests_carry_no_token_and_no_body_when_null()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, "{}"));
        h.SignIn();
        await h.Api.PostAsync<JsonElement>("/v1/auth/password/forgot", null, new RequestOptions { Anonymous = true }, Ct);
        var r = Assert.Single(h.Handler.Requests);
        Assert.Null(r.Header("Authorization"));
        Assert.Null(r.Body);
    }

    [Fact]
    public async Task Builds_escaped_queries_and_skips_nulls()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, "[]"));
        await h.Api.GetAsync<JsonElement>("/v1/search", RequestOptions.WithQuery(("q", "a b&c"), ("kind", null), ("exact", true), ("n", 3)), Ct);
        await h.Api.GetAsync<JsonElement>("/v1/search?x=1", RequestOptions.WithQuery(("q", "z")), Ct);
        var urls = h.Handler.Requests.Select(r => r.Uri.PathAndQuery).ToList();
        Assert.Equal("/v1/search?q=a%20b%26c&exact=true&n=3", urls[0]);
        Assert.Equal("/v1/search?x=1&q=z", urls[1]);
    }

    [Fact]
    public async Task Captures_etags_headers_and_status()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.Created, """{"id":"d_1","display_name":"Doc"}""", r =>
        {
            r.Headers.ETag = new EntityTagHeaderValue("\"12\"", isWeak: true);
            r.Headers.Add("RateLimit-Remaining", "9");
        }));
        var response = await h.Api.SendAsync<Thing>(HttpMethod.Post, "/v1/documents", new { title = "Doc" }, ct: Ct);
        Assert.Equal(201, response.Status);
        Assert.Equal("W/\"12\"", response.ETag);
        Assert.Equal("12", response.Version);
        Assert.Equal("9", response.Headers["ratelimit-remaining"]);
        Assert.Equal("d_1", response.Value.Id);
    }

    [Theory]
    [InlineData("W/\"12\"", "12")]
    [InlineData("\"7\"", "7")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Etag_versions(string? etag, string? version)
    {
        Assert.Equal(version, ETagValue.Version(etag));
    }

    [Fact]
    public void Weak_etags()
    {
        Assert.Equal("W/\"3\"", ETagValue.Weak("3"));
    }

    [Fact]
    public async Task Empty_bodies_read_as_defaults()
    {
        var h = new Harness(_ => new HttpResponseMessage(HttpStatusCode.NoContent) { Content = new StringContent("") });
        var response = await h.Api.DeleteAsync("/v1/messages/m_1", ct: Ct);
        Assert.Equal(204, response.Status);
        Assert.Equal(JsonValueKind.Undefined, response.Value.ValueKind);
        Assert.Null(await h.Api.GetAsync<Thing>("/v1/x", ct: Ct));
    }

    [Fact]
    public async Task Reads_and_posts_bytes()
    {
        var h = new Harness(r => r.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
            : FakeHandler.Json(HttpStatusCode.OK, """{"id":"i_1","display_name":"import"}"""));
        var bytes = await h.Api.GetBytesAsync("/v1/exports/e_1/file", ct: Ct);
        Assert.Equal([1, 2, 3], bytes.Value);

        var posted = await h.Api.PostBytesAsync<Thing>("/v1/imports", [9, 9], "text/csv", ct: Ct);
        Assert.Equal("i_1", posted.Value.Id);
        Assert.Equal("text/csv", h.Handler.Requests.Last().Header("Content-Type"));
    }

    // ── Paging ──

    [Fact]
    public async Task Page_all_walks_every_cursor()
    {
        var h = new Harness(r => r.Uri.Query switch
        {
            "?limit=2" => FakeHandler.Json(HttpStatusCode.OK, """{"data":["a","b"],"page":{"next_cursor":"c2","has_more":true}}"""),
            "?limit=2&cursor=c2" => FakeHandler.Json(HttpStatusCode.OK, """{"data":["c","d"],"page":{"next_cursor":"c3","has_more":true}}"""),
            "?limit=2&cursor=c3" => FakeHandler.Json(HttpStatusCode.OK, """{"data":["e"],"page":{"next_cursor":"c4","has_more":false}}"""),
            _ => FakeHandler.Error(HttpStatusCode.BadRequest, "invalid_cursor"),
        });

        var all = new List<string>();
        await foreach (var item in h.Api.PageAllAsync<string>("/v1/things", limit: 2, ct: Ct)) all.Add(item);

        Assert.Equal(["a", "b", "c", "d", "e"], all);
        Assert.Equal(3, h.Handler.Requests.Count);
    }

    [Fact]
    public async Task Get_page_keeps_existing_query_values()
    {
        var h = new Harness(_ => FakeHandler.Json(HttpStatusCode.OK, """{"data":[],"page":{"has_more":false}}"""));
        var page = await h.Api.GetPageAsync<string>("/v1/things", new PageRequest(10, "cur"), RequestOptions.WithQuery(("tab", "home")), Ct);
        Assert.Empty(page.Data);
        Assert.Equal("?tab=home&limit=10&cursor=cur", h.Handler.Requests.Single().Uri.Query);
    }

    // ── Refresh ──

    private static Func<SeenRequest, CancellationToken, Task<HttpResponseMessage>> RefreshingServer(
        Action? onRefresh = null, Func<SeenRequest, HttpResponseMessage>? refreshResponse = null)
    {
        return async (r, ct) =>
        {
            if (r.Path == "/v1/auth/refresh")
            {
                onRefresh?.Invoke();
                await Task.Delay(50, ct); // let other callers pile up behind the gate
                return refreshResponse?.Invoke(r) ?? FakeHandler.Json(HttpStatusCode.OK,
                    """{"token":"ilt_new","refresh_token":"ilr_new","token_type":"Bearer","expires_at":"2027-01-01T00:00:00Z"}""");
            }
            return r.Bearer switch
            {
                "ilt_new" or "ilt_other" => FakeHandler.Json(HttpStatusCode.OK, $$"""{"token":"{{r.Bearer}}"}"""),
                _ => FakeHandler.Error(HttpStatusCode.Unauthorized, "unauthenticated", "Token expired."),
            };
        };
    }

    [Fact]
    public async Task Refreshes_exactly_once_for_parallel_calls_then_retries()
    {
        var refreshes = 0;
        var h = new Harness(RefreshingServer(() => Interlocked.Increment(ref refreshes)));
        h.SignIn();

        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct)));

        Assert.Equal(1, refreshes);
        Assert.All(results, r => Assert.Equal("ilt_new", r.GetProperty("token").GetString()));
        var refresh = Assert.Single(h.Handler.To("/v1/auth/refresh"));
        Assert.Null(refresh.Header("Authorization"));
        Assert.Equal("{\"refresh_token\":\"ilr_old\"}", refresh.Body);
        var stored = h.Sessions.Active!;
        Assert.Equal("ilt_new", stored.AccessToken);
        Assert.Equal("ilr_new", stored.RefreshToken);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), stored.ExpiresAt);
        Assert.Empty(h.Ended);
    }

    [Fact]
    public async Task A_lost_refresh_race_uses_the_newer_stored_pair()
    {
        Harness h = null!;
        h = new Harness(RefreshingServer(
            onRefresh: () => h.Sessions.UpdateTokens("u_ada", "ilt_other", "ilr_other", DateTimeOffset.UtcNow.AddDays(30)),
            refreshResponse: _ => FakeHandler.Error(HttpStatusCode.Unauthorized, "unauthenticated", "Refresh token already used.")));
        h.SignIn();

        var result = await h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct);

        Assert.Equal("ilt_other", result.GetProperty("token").GetString());
        Assert.Empty(h.Ended);
    }

    [Fact]
    public async Task A_failed_refresh_ends_the_session()
    {
        var h = new Harness(RefreshingServer(refreshResponse: _ => FakeHandler.Error(HttpStatusCode.Unauthorized, "unauthenticated", "Sign in again.")));
        h.SignIn();

        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct));

        Assert.Equal(ErrorCodes.Unauthenticated, e.Code);
        Assert.Equal(HttpStatusCode.Unauthorized, e.Status);
        var ended = Assert.Single(h.Ended);
        Assert.Equal("u_ada", ended.AccountId);
        Assert.Equal(SessionEndReason.SignInRequired, ended.Reason);
        Assert.Equal("Sign in again.", ended.Detail);
    }

    [Fact]
    public async Task A_refresh_refused_for_subscription_ends_access()
    {
        var h = new Harness(RefreshingServer(refreshResponse: _ => FakeHandler.Error(HttpStatusCode.Unauthorized, "subscription_required", "Lapsed.")));
        h.SignIn();

        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct));

        Assert.Equal(ErrorCodes.SubscriptionRequired, e.Code);
        Assert.Equal(SessionEndReason.AccessEnded, Assert.Single(h.Ended).Reason);
    }

    [Fact]
    public async Task Refreshing_a_removed_account_ends_the_session()
    {
        var h = new Harness(RefreshingServer());
        var session = h.SignIn();
        h.Sessions.Remove(session.AccountId);

        await Assert.ThrowsAsync<ApiException>(() => h.Api.RefreshAsync(session, Ct));
        Assert.Equal(SessionEndReason.SignInRequired, Assert.Single(h.Ended).Reason);
        Assert.Empty(h.Handler.Requests);
    }

    [Fact]
    public async Task Subscription_required_raises_access_ended_without_refreshing()
    {
        var h = new Harness(_ => FakeHandler.Error(HttpStatusCode.Unauthorized, "subscription_required", "Your access ended."));
        h.SignIn();

        var e = await Assert.ThrowsAsync<ApiException>(() => h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct));

        Assert.Equal(ErrorCodes.SubscriptionRequired, e.Code);
        Assert.Equal("Your access ended.", e.Message);
        var ended = Assert.Single(h.Ended);
        Assert.Equal(SessionEndReason.AccessEnded, ended.Reason);
        Assert.Empty(h.Handler.To("/v1/auth/refresh"));
    }

    [Fact]
    public async Task Anonymous_401s_never_refresh()
    {
        var h = new Harness(_ => FakeHandler.Error(HttpStatusCode.Unauthorized, "unauthenticated", "Wrong password."));
        h.SignIn();
        var e = await Assert.ThrowsAsync<ApiException>(() =>
            h.Api.PostAsync<JsonElement>("/v1/auth/login", new { }, new RequestOptions { Anonymous = true }, Ct));
        Assert.Equal("Wrong password.", e.Message);
        Assert.Single(h.Handler.Requests);
    }

    [Fact]
    public async Task Account_override_uses_that_accounts_token()
    {
        var h = new Harness(r => FakeHandler.Json(HttpStatusCode.OK, $$"""{"token":"{{r.Bearer}}"}"""));
        h.SignIn("u_ada", access: "ilt_ada");
        h.SignIn("u_grace", access: "ilt_grace");
        h.Sessions.Activate("u_ada");

        h.Api.AccountIdOverride = "u_grace";
        var result = await h.Api.GetAsync<JsonElement>("/v1/me", ct: Ct);

        Assert.Equal("ilt_grace", result.GetProperty("token").GetString());
    }
}
