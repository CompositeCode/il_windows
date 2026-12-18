namespace InterlinedList.Presentation.Social;

/// <summary>
/// Decides whether a realtime notification also raises a Windows toast (spec §10.5, §13:
/// per-category preferences, quiet hours, pause). Settings provides the real policy.
/// </summary>
public interface IToastPolicy
{
    bool ShouldShow(string category);
}

/// <summary>The default until Settings registers its own: every notification toasts.</summary>
public sealed class AllowAllToastPolicy : IToastPolicy
{
    public bool ShouldShow(string category) => true;
}

/// <summary>A policy from a delegate (handy for tests and simple hosts).</summary>
public sealed class DelegateToastPolicy(Func<string, bool> shouldShow) : IToastPolicy
{
    public bool ShouldShow(string category) => shouldShow(category);
}
