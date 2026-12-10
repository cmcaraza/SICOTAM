using System.Net.Sockets;

namespace SICOTAM.Services;

public sealed class NoOpWifiNetworkMonitorService : IWifiNetworkMonitorService
{
    public event Action<bool>? WifiReady { add { } remove { } }
    public event Action? WifiLost { add { } remove { } }

    public bool IsWifiBound => true;

    public void StartMonitoring() { }
    public void StopMonitoring() { }
    public void Dispose() { }
    public bool TryBindSocketToWifi(Socket socket) => true;
}
