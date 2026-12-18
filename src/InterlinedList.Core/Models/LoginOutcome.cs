using System.Text.Json;
using InterlinedList.Core.Json;

namespace InterlinedList.Core.Models;

/// <summary>
/// The three shapes <c>POST /v1/auth/login</c>, <c>/signup</c> and <c>/mfa/verify</c> can return:
/// signed in, two-factor needed, or no access.
/// </summary>
public abstract record LoginOutcome
{
    public sealed record SignedIn(SignInResult Result) : LoginOutcome;
    public sealed record TwoFactorRequired(MfaChallenge Challenge) : LoginOutcome;
    public sealed record NoAccess(AccessNone Access) : LoginOutcome;

    public static LoginOutcome Parse(JsonElement json)
    {
        if (json.TryGetProperty("mfa_required", out var mfa) && mfa.ValueKind == JsonValueKind.True)
            return new TwoFactorRequired(IlJson.Deserialize<MfaChallenge>(json)!);
        if (json.TryGetProperty("access", out var access) && access.GetString() == "none")
            return new NoAccess(IlJson.Deserialize<AccessNone>(json)!);
        return new SignedIn(IlJson.Deserialize<SignInResult>(json)!);
    }
}
