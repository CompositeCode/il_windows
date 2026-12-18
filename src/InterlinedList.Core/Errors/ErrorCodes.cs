namespace InterlinedList.Core.Errors;

/// <summary>Error codes from the Errors guide that the client acts on.</summary>
public static class ErrorCodes
{
    public const string Unauthenticated = "unauthenticated";
    public const string SubscriptionRequired = "subscription_required";
    public const string PlatformSessionRequired = "platform_session_required";
    public const string PlanRequired = "plan_required";
    public const string ReauthenticationRequired = "reauthentication_required";
    public const string MfaNotEnabled = "mfa_not_enabled";
    public const string TooManyAttempts = "too_many_attempts";
    public const string VersionConflict = "version_conflict";
    public const string PreconditionRequired = "precondition_required";
    public const string InvalidIfMatch = "invalid_if_match";
    public const string RateLimited = "rate_limited";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string IdempotencyInProgress = "idempotency_in_progress";
    public const string InvalidCursor = "invalid_cursor";
    public const string ScopeMissing = "scope_missing";
    public const string ValidationFailed = "validation_failed";
    public const string NotFound = "not_found";
    public const string Forbidden = "forbidden";
    public const string MediaNotReady = "media_not_ready";
    public const string PayloadTooLarge = "payload_too_large";
    public const string HandleTaken = "handle_taken";
    public const string LimitReached = "limit_reached";
    public const string EmailUnverified = "email_unverified";
    public const string StandingRestricted = "standing_restricted";
    public const string StandingSuspended = "standing_suspended";
    public const string Network = "network_error";
}
