namespace InterlinedList.Presentation.Services;

/// <summary>
/// A feature service that must exist from app start, before any page is shown (for example a
/// realtime listener or link handlers). Register with <c>services.AddSingleton&lt;IAppStartup, …&gt;()</c>;
/// the shell starts each one once, when it's created.
/// </summary>
public interface IAppStartup
{
    void Start();
}
