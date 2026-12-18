namespace InterlinedList.Api.Auth;

/// <summary>One signed-in account's device-token pair.</summary>
public sealed record AccountSession(
    string AccountId,
    string Handle,
    string DisplayName,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    DateTimeOffset SignedInAt);
