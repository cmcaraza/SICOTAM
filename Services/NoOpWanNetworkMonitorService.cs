using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SICOTAM.Services;

public sealed class NoOpWanNetworkMonitorService : IWanNetworkMonitorService
{
    private readonly object _sync = new();

    public event Action<IPAddress?, string?>? WanStateChanged;

    public bool IsVpnActive { get; private set; }
    public IPAddress? LocalWanIp { get; private set; }
    public string? InterfaceName { get; private set; }
    public bool IsTailscaleInstalled => false;

    public void StartMonitoring() => RefreshNow();

    public void StopMonitoring()
    {
        bool changed;
        lock (_sync)
        {
            changed = IsVpnActive || LocalWanIp is not null;
            IsVpnActive = false;
            LocalWanIp = null;
            InterfaceName = null;
        }

        if (changed)
            WanStateChanged?.Invoke(null, null);
    }

    public void RefreshNow()
    {
        IPAddress? detectedIp = null;
        string? detectedIf = null;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    if (IsTailscaleCgnatIpv4(uni.Address))
                    {
                        detectedIp = uni.Address;
                        detectedIf = nic.Name;
                        break;
                    }
                }

                if (detectedIp is not null)
                    break;
            }
        }
        catch
        {
        }

        bool changed;
        lock (_sync)
        {
            bool nextActive = detectedIp is not null;
            changed = IsVpnActive != nextActive ||
                      !Equals(LocalWanIp, detectedIp) ||
                      !string.Equals(InterfaceName, detectedIf, StringComparison.OrdinalIgnoreCase);

            IsVpnActive = nextActive;
            LocalWanIp = detectedIp;
            InterfaceName = detectedIf;
        }

        if (changed)
            WanStateChanged?.Invoke(detectedIp, detectedIf);
    }

    public bool TryRequestConnectVpn() => false;
    public bool TryRequestDisconnectVpn() => false;
    public bool TryOpenTailscaleApp() => false;

    public void Dispose() => StopMonitoring();

    private static bool IsTailscaleCgnatIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] b = ip.GetAddressBytes();
        // Rango CGNAT Tailscale: 100.64.0.0/10 (100.64.0.0 - 100.127.255.255)
        return b[0] == 100 && (b[1] & 0xC0) == 0x40;
    }
}
