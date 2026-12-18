using InterlinedList.Core.Gating;
using InterlinedList.Core.Json;
using InterlinedList.Core.Models;

namespace InterlinedList.Core.Tests;

public sealed class CapabilityGateTests
{
    private static Capabilities Parse(string json) => IlJson.Deserialize<Capabilities>(json)!;

    private static readonly Capabilities FreePlan = Parse("""
        {
          "access": "full", "plan": "free", "standing": "active", "email_verified": true,
          "roles": ["member"], "permissions": ["use"],
          "can": { "post_message": true, "reply": true, "create_list": false, "use_ai": false, "send_dm": false, "share": true },
          "denials": { "create_list": "limit_reached", "use_ai": "plan_required" }
        }
        """);

    [Fact]
    public void Without_capabilities_everything_is_open()
    {
        var gate = new CapabilityGate();
        Assert.Equal(Gate.Open, gate.Check(Actions.PostMessage));
        Assert.True(gate.Can("anything"));
        Assert.False(gate.IsFreePlan);
        Assert.True(gate.EmailVerified);
        Assert.Equal("active", gate.Standing);
    }

    [Fact]
    public void Allowed_actions_are_open()
    {
        var gate = new CapabilityGate(FreePlan);
        Assert.Equal(Gate.Open, gate.Check(Actions.PostMessage));
        Assert.True(gate.Can(Actions.Share));
    }

    [Fact]
    public void Denied_actions_carry_the_reason_and_an_explanation()
    {
        var gate = new CapabilityGate(FreePlan);

        var lists = gate.Check(Actions.CreateList);
        Assert.False(lists.Allowed);
        Assert.Equal("limit_reached", lists.Reason);
        Assert.Equal("You've reached your Free plan limit. Upgrade to Standard to create more.", lists.Explanation);

        var ai = gate.Check(Actions.UseAi);
        Assert.Equal(new Gate(false, "plan_required", "This needs InterlinedList Standard."), ai);
    }

    [Fact]
    public void Denied_without_a_reason_gets_a_generic_explanation()
    {
        var gate = new CapabilityGate(FreePlan);
        Assert.Equal(new Gate(false, null, "You can't do this right now."), gate.Check(Actions.SendDm));
    }

    [Fact]
    public void Unknown_actions_are_allowed_unless_the_server_denies_them()
    {
        var gate = new CapabilityGate(FreePlan);
        Assert.True(gate.Can("teleport"));

        var withExtras = new CapabilityGate(Parse("""
            { "plan": "standard", "can": { "new_thing": false, "other_thing": true, "extra_denied": false }, "denials": { "new_thing": "email_unverified" } }
            """));
        Assert.Equal(new Gate(false, "email_unverified", "Verify your email address to do this."), withExtras.Check("new_thing"));
        Assert.True(withExtras.Can("other_thing"));
        Assert.False(withExtras.Can("extra_denied"));
        Assert.False(withExtras.IsFreePlan);
    }

    [Fact]
    public void A_denial_without_a_can_entry_still_denies()
    {
        var gate = new CapabilityGate(Parse("""{ "can": {}, "denials": { "future_action": "standing_restricted" } }"""));
        Assert.Equal(new Gate(false, "standing_restricted", "Your account is restricted to reading."), gate.Check("future_action"));
    }

    [Fact]
    public void Reads_plan_verification_and_standing()
    {
        var gate = new CapabilityGate(Parse("""{ "plan": "free", "email_verified": false, "standing": "restricted" }"""));
        Assert.True(gate.IsFreePlan);
        Assert.False(gate.EmailVerified);
        Assert.Equal("restricted", gate.Standing);
    }

    [Theory]
    [InlineData("email_unverified", "Verify your email address to do this.")]
    [InlineData("plan_required", "This needs InterlinedList Standard.")]
    [InlineData("limit_reached", "You've reached your Free plan limit. Upgrade to Standard to create more.")]
    [InlineData("subscription_required", "Your access to InterlinedList has ended.")]
    [InlineData("standing_restricted", "Your account is restricted to reading.")]
    [InlineData("standing_suspended", "Your account is suspended.")]
    [InlineData("rate_limited", "You're doing that too often. Try again shortly.")]
    [InlineData("scope_missing", "This sign-in can't do that.")]
    [InlineData("something_new", "You can't do this right now.")]
    [InlineData(null, "You can't do this right now.")]
    public void Explains_every_reason(string? reason, string expected)
    {
        Assert.Equal(expected, CapabilityGate.Explain(reason));
    }

    [Fact]
    public void Action_keys_match_the_capabilities_contract()
    {
        var keys = typeof(CapabilitiesCan).GetProperties()
            .Select(p => p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
                .Cast<System.Text.Json.Serialization.JsonPropertyNameAttribute>().FirstOrDefault()?.Name)
            .OfType<string>().ToHashSet();
        foreach (var field in typeof(Actions).GetFields())
            Assert.Contains((string)field.GetValue(null)!, keys);
    }
}
