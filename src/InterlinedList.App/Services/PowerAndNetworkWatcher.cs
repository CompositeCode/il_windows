using InterlinedList.Presentation.Services;
using Microsoft.Windows.System.Power;
using Windows.Networking.Connectivity;

namespace InterlinedList.App.Services;

/// <summary>
/// After sleep/resume or a network change the socket is assumed dead: reconnect at once and catch
/// up (Realtime guide, "Desktop sleep and wake, network changes").
/// </summary>
public sealed class PowerAndNetworkWatcher(AppSession session)
{
    public void Start()
    {
        NetworkInformation.NetworkStatusChanged += _ => session.Realtime?.ForceReconnect();
        PowerManager.SystemSuspendStatusChanged += (_, _) =>
        {
            if (PowerManager.SystemSuspendStatus is SystemSuspendStatus.AutoResume or SystemSuspendStatus.ManualResume)
                session.Realtime?.ForceReconnect();
        };
    }
}
