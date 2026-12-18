namespace InterlinedList.Api;

public sealed class ApiOptions
{
    /// <summary>Server root. Paths already include <c>/v1</c>.</summary>
    public Uri BaseUrl { get; set; } = new("https://interlinedlist.com");

    public string UserAgent { get; set; } = "InterlinedList-Windows/0.1.0";

    /// <summary>Labels this device's sessions as Windows (<c>client_kind</c> gained <c>windows</c>, #556).</summary>
    public string ClientKind { get; set; } = "windows";

    public string DeviceLabel { get; set; } = $"{Environment.MachineName} (Windows)";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
