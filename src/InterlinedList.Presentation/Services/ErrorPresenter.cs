using InterlinedList.Core.Errors;
using InterlinedList.Core.Gating;

namespace InterlinedList.Presentation.Services;

/// <summary>Turns API errors into short, human messages (Errors guide).</summary>
public static class ErrorPresenter
{
    public static string Describe(Exception ex) => ex switch
    {
        ApiException api => Describe(api),
        OperationCanceledException => "Cancelled.",
        _ => "Something went wrong. " + ex.Message,
    };

    public static string Describe(ApiException ex)
    {
        switch (ex.Code)
        {
            case ErrorCodes.RateLimited:
                return ex.RetryAfter is { } wait && wait > TimeSpan.Zero
                    ? $"You're doing that too often. Try again in {Humanize(wait)}."
                    : "You're doing that too often. Try again shortly.";
            case ErrorCodes.VersionConflict:
                return "Someone else changed this while you were editing. Reload to see their changes.";
            case ErrorCodes.PlatformSessionRequired:
                return "For account changes, please sign in again.";
            case ErrorCodes.MfaNotEnabled:
                return "Turn on two-factor authentication first, in Settings → Account.";
            case ErrorCodes.PlanRequired:
            case ErrorCodes.LimitReached:
            case ErrorCodes.EmailUnverified:
            case ErrorCodes.StandingRestricted:
            case ErrorCodes.StandingSuspended:
                return string.IsNullOrWhiteSpace(ex.Message) ? CapabilityGate.Explain(ex.Code) : ex.Message;
            case ErrorCodes.Network:
                return ex.Message;
        }
        var fields = ex.FieldErrors;
        if (fields.Count > 0)
            return ex.Message + " " + string.Join(" ", fields.Select(f => $"{f.Key}: {f.Value}."));
        return string.IsNullOrWhiteSpace(ex.Message) ? "Something went wrong." : ex.Message;
    }

    public static string Humanize(TimeSpan span) => span.TotalSeconds switch
    {
        < 60 => $"{Math.Max(1, (int)Math.Ceiling(span.TotalSeconds))} seconds",
        < 3600 => $"{(int)Math.Ceiling(span.TotalMinutes)} minutes",
        _ => $"{(int)Math.Ceiling(span.TotalHours)} hours",
    };
}
