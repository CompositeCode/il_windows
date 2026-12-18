namespace InterlinedList.Api.Auth;

public enum SessionEndReason
{
    /// <summary>Refresh failed; the person needs to sign in again.</summary>
    SignInRequired,
    /// <summary><c>401 subscription_required</c>: access ended.</summary>
    AccessEnded,
    /// <summary>Realtime <c>session.revoked</c> or an explicit sign-out.</summary>
    Revoked,
}

public sealed class SessionEndedEventArgs(string accountId, SessionEndReason reason, string? detail = null) : EventArgs
{
    public string AccountId { get; } = accountId;
    public SessionEndReason Reason { get; } = reason;
    public string? Detail { get; } = detail;
}
