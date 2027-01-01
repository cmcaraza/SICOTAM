using System.Net;

namespace SICOTAM.Services;

public interface IWanNetworkMonitorService : IDisposable
{
    /// <summary>
    /// Se dispara cuando cambia el estado del túnel VPN / Tailscale (IP 100.x.y.z y nombre de interfaz, ej. tun0).
    /// Si el túnel cae o no tiene IP válida, ambos argumentos llegan en null.
    /// </summary>
    event Action<IPAddress?, string?>? WanStateChanged;

    bool IsVpnActive { get; }
    IPAddress? LocalWanIp { get; }
    string? InterfaceName { get; }
    bool IsTailscaleInstalled { get; }

    void StartMonitoring();
    void StopMonitoring();
    void RefreshNow();

    bool TryRequestConnectVpn();
    bool TryRequestDisconnectVpn();
    bool TryOpenTailscaleApp();
}
