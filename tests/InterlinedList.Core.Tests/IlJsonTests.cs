using System.Net;
using System.Text.Json;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Tests;

public sealed class IlJsonTests
{
    private sealed record Sample(string DisplayName, int? ReplyCount, bool IsPrivate, Dictionary<string, int> PerKind);

    [Fact]
    public void Writes_snake_case_and_omits_nulls()
    {
        var json = IlJson.Serialize(new Sample("Ada", null, true, new() { ["SomeKey"] = 1 }));
        Assert.Equal("{\"display_name\":\"Ada\",\"is_private\":true,\"per_kind\":{\"SomeKey\":1}}", json);
    }

    [Fact]
    public void Reads_snake_case_case_insensitively_and_numbers_from_strings()
    {
        var s = IlJson.Deserialize<Sample>("{\"display_name\":\"Ada\",\"REPLY_COUNT\":\"4\",\"is_private\":false,\"per_kind\":{}}")!;
        Assert.Equal("Ada", s.DisplayName);
        Assert.Equal(4, s.ReplyCount);
    }

    [Fact]
    public void Options_are_shared_and_read_only()
    {
        Assert.Same(IlJson.Options, IlJson.Options);
        Assert.True(IlJson.Options.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => IlJson.Options.WriteIndented = true);
    }

    [Fact]
    public void Generated_models_keep_unknown_fields_on_a_round_trip()
    {
        const string json = """{"id":"u_1","handle":"ada","display_name":"Ada","future_field":{"nested":[1,2]},"another":"x"}""";
        var me = IlJson.Deserialize<Me>(json)!;
        Assert.Equal("ada", me.Handle);
        Assert.NotNull(me.ExtensionData);
        Assert.Equal("x", me.ExtensionData["another"].GetString());

        using var written = JsonDocument.Parse(IlJson.Serialize(me));
        Assert.Equal("[1,2]", written.RootElement.GetProperty("future_field").GetProperty("nested").GetRawText());
        Assert.Equal("x", written.RootElement.GetProperty("another").GetString());
    }

    [Fact]
    public void Reads_pages()
    {
        var page = IlJson.Deserialize<Page<Me>>("""
            {"data":[{"id":"u_1","handle":"ada","display_name":"Ada"}],"page":{"next_cursor":"c2","has_more":true,"total":"10"},"extra":1}
            """)!;
        Assert.Equal("ada", Assert.Single(page.Data).Handle);
        Assert.Equal("c2", page.PageInfo.NextCursor);
        Assert.True(page.PageInfo.HasMore);
        Assert.Equal(10, page.PageInfo.Total);
        Assert.True(page.ExtensionData!.ContainsKey("extra"));

        var list = IlJson.Deserialize<DataList<string>>("""{"data":["a","b"]}""")!;
        Assert.Equal(["a", "b"], list.Data);
    }

    [Fact]
    public void Page_request_first_defaults_to_25()
    {
        Assert.Equal(new PageRequest(25, null), PageRequest.First());
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Login_outcome_signed_in()
    {
        var outcome = LoginOutcome.Parse(Json("""
            {"token":"ilt_a","refresh_token":"ilr_b","token_type":"Bearer","expires_at":"2026-04-01T00:00:00Z","access":"full","needs_handle":true,
             "me":{"id":"u_1","handle":"ada","display_name":"Ada"}}
            """));
        var signedIn = Assert.IsType<LoginOutcome.SignedIn>(outcome);
        Assert.Equal("ilt_a", signedIn.Result.Token);
        Assert.Equal("ilr_b", signedIn.Result.RefreshToken);
        Assert.True(signedIn.Result.NeedsHandle);
        Assert.Equal("u_1", signedIn.Result.Me.Id);
    }

    [Fact]
    public void Login_outcome_two_factor()
    {
        var outcome = LoginOutcome.Parse(Json("""{"mfa_required":true,"mfa_ticket":"mt_1","methods":["totp","recovery_code"],"expires_in":300}"""));
        var mfa = Assert.IsType<LoginOutcome.TwoFactorRequired>(outcome);
        Assert.Equal("mt_1", mfa.Challenge.MfaTicket);
        Assert.Equal(["totp", "recovery_code"], mfa.Challenge.Methods);
        Assert.Equal(300, mfa.Challenge.ExpiresIn);
    }

    [Fact]
    public void Login_outcome_no_access()
    {
        var outcome = LoginOutcome.Parse(Json("""
            {"access":"none","reason":"removed","help_url":"https://interlinedlist.com/help",
             "platform_session":{"access_token":"pa","refresh_token":"pr","expires_in":3600}}
            """));
        var none = Assert.IsType<LoginOutcome.NoAccess>(outcome);
        Assert.Equal("removed", none.Access.Reason);
        Assert.Equal("pa", none.Access.PlatformSession.AccessToken);
    }

    [Fact]
    public void Login_outcome_mfa_false_is_not_a_challenge()
    {
        var outcome = LoginOutcome.Parse(Json("""{"mfa_required":false,"token":"ilt_a","refresh_token":"ilr_b","access":"full","me":{"id":"u_1"}}"""));
        Assert.IsType<LoginOutcome.SignedIn>(outcome);
    }

    [Fact]
    public void Api_exception_reads_field_errors_in_both_shapes()
    {
        var asObject = new ApiException(HttpStatusCode.UnprocessableEntity, ErrorCodes.ValidationFailed, "Check the form.",
            Json("""{"fields":{"email":"Enter an email address.","age":{"min":13}}}"""));
        Assert.Equal("Enter an email address.", asObject.FieldErrors["email"]);
        Assert.Equal("{\"min\":13}", asObject.FieldErrors["age"]);

        var asArray = new ApiException(HttpStatusCode.UnprocessableEntity, ErrorCodes.ValidationFailed, "Check the form.",
            Json("""{"fields":[{"field":"handle","message":"Taken."},{"field":"title","code":"too_long"},{"message":"no field"}]}"""));
        Assert.Equal(2, asArray.FieldErrors.Count);
        Assert.Equal("Taken.", asArray.FieldErrors["handle"]);
        Assert.Equal("too_long", asArray.FieldErrors["title"]);

        Assert.Empty(new ApiException(HttpStatusCode.BadRequest, "x", "y").FieldErrors);
        Assert.True(asArray.Is(ErrorCodes.ValidationFailed));
        Assert.False(asArray.Is("VALIDATION_FAILED"));
    }
}
