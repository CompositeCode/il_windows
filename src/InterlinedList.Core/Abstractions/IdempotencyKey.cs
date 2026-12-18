namespace InterlinedList.Core.Abstractions;

/// <summary>One key per user action, reused on retry (Conventions guide: 24 h).</summary>
public static class IdempotencyKey
{
    public static string New() => Guid.NewGuid().ToString("D");
}
