using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Android.Content;
using Android.Net;
using SICOTAM.Services;

namespace SICOTAM.Platforms.Android;

public sealed class AndroidWanNetworkMonitorService : IWanNetworkMonitorService
{
    public const string TailscalePackageName = "com.tailscale.ipn";
    public const string TailscaleReceiverClass = "com.tailscale.ipn.IPNReceiver";
    public const string ActionConnectVpn = "com.tailscale.ipn.CONNECT_VPN";
    public const string ActionDisconnectVpn = "com.tailscale.ipn.DISCONNECT_VPN";

    private readonly object _sync = new();
    private ConnectivityManager? _connectivityManager;
    private VpnNetworkCallback? _callback;
    private Network? _currentVpnNetwork;
    private bool _isMonitoring;

    public event Action<IPAddress?, string?>? WanStateChanged;

    public bool IsVpnActive { get; private set; }
    public IPAddress? LocalWanIp { get; private set; }
    public string? InterfaceName { get; private set; }

    public bool IsTailscaleInstalled
    {
        get
        {
            try
            {
                var context = global::Android.App.Application.Context;
                using Intent? launchIntent = context.PackageManager?.GetLaunchIntentForPackage(TailscalePackageName);
                return launchIntent is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    public void StartMonitoring()
    {
        lock (_sync)
        {
            if (_isMonitoring)
                return;

            var context = global::Android.App.Application.Context;
            _connectivityManager = context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
            if (_connectivityManager is null)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidWanMonitor] No se pudo obtener ConnectivityManager.");
                return;
            }

            // Doctrina v2.0.0: observar TRANSPORT_VPN removiendo NET_CAPABILITY_NOT_VPN para detectar tun0 (100.x.y.z)
            using var builder = new NetworkRequest.Builder();
            builder.AddTransportType(TransportType.Vpn);
            builder.RemoveCapability(NetCapability.NotVpn);

            using NetworkRequest? request = builder.Build();
            if (request is null)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidWanMonitor] No se pudo construir NetworkRequest VPN.");
                return;
            }

            _callback = new VpnNetworkCallback(this);
            try
            {
                _connectivityManager.RegisterNetworkCallback(request, _callback);
                _isMonitoring = true;
                System.Diagnostics.Debug.WriteLine("[AndroidWanMonitor] Monitoreo VPN/Tailscale iniciado.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error registrando callback VPN: {ex.Message}");
                _callback?.Dispose();
                _callback = null;
                return;
            }
        }

        // Lectura inicial inmediata por si Tailscale ya estaba activo antes de abrir SIMEDT
        RefreshNow();
    }

    public void StopMonitoring()
    {
        bool hadState;

        lock (_sync)
        {
            if (!_isMonitoring)
                return;

            try
            {
                if (_connectivityManager is not null && _callback is not null)
                    _connectivityManager.UnregisterNetworkCallback(_callback);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error al detener callback VPN: {ex.Message}");
            }

            hadState = IsVpnActive || LocalWanIp is not null;
            _currentVpnNetwork = null;
            IsVpnActive = false;
            LocalWanIp = null;
            InterfaceName = null;
            _callback?.Dispose();
            _callback = null;
            _isMonitoring = false;
        }

        if (hadState)
            WanStateChanged?.Invoke(null, null);
    }

    public void RefreshNow()
    {
        ConnectivityManager? cm;
        lock (_sync)
        {
            cm = _connectivityManager ??
                 global::Android.App.Application.Context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
        }

        Network? foundNetwork = null;
        IPAddress? foundIp = null;
        string? foundIfName = null;

        if (cm is not null)
        {
            try
            {
#pragma warning disable CA1422
                Network[]? networks = cm.GetAllNetworks();
#pragma warning restore CA1422
                if (networks is not null)
                {
                    foreach (Network net in networks)
                    {
                        using NetworkCapabilities? caps = cm.GetNetworkCapabilities(net);
                        if (caps is null || !caps.HasTransport(TransportType.Vpn))
                            continue;

                        using LinkProperties? lp = cm.GetLinkProperties(net);
                        if (TryExtractTailscaleFromLinkProperties(lp, out IPAddress? ip, out string? ifName))
                        {
                            foundNetwork = net;
                            foundIp = ip;
                            foundIfName = ifName;
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error escaneando redes VPN: {ex.Message}");
            }
        }

        if (foundIp is null)
        {
            TryExtractTailscaleFromSystemInterfaces(out foundIp, out foundIfName);
        }

        ApplyDetectedState(foundNetwork, foundIp, foundIfName);
    }

    public bool TryRequestConnectVpn() => SendTailscaleBroadcast(ActionConnectVpn);

    public bool TryRequestDisconnectVpn() => SendTailscaleBroadcast(ActionDisconnectVpn);

    public bool TryOpenTailscaleApp()
    {
        try
        {
            var context = global::Android.App.Application.Context;
            using Intent? launchIntent = context.PackageManager?.GetLaunchIntentForPackage(TailscalePackageName);
            if (launchIntent is null)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidWanMonitor] Tailscale no encontrado (revisar <queries> o instalación).");
                return false;
            }

            launchIntent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(launchIntent);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error abriendo Tailscale: {ex.Message}");
            return false;
        }
    }

    private bool SendTailscaleBroadcast(string action)
    {
        try
        {
            var context = global::Android.App.Application.Context;
            using var intent = new Intent(action);
            intent.SetComponent(new ComponentName(TailscalePackageName, TailscaleReceiverClass));
            intent.SetPackage(TailscalePackageName);
            context.SendBroadcast(intent);
            System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Broadcast enviado a Tailscale: {action}");
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error enviando broadcast {action}: {ex.Message}");
            return false;
        }
    }

    private void HandleVpnAvailable(Network network)
    {
        ConnectivityManager? cm;
        lock (_sync)
        {
            if (!_isMonitoring)
                return;
            cm = _connectivityManager;
        }

        if (cm is null)
            return;

        try
        {
            using LinkProperties? lp = cm.GetLinkProperties(network);
            if (TryExtractTailscaleFromLinkProperties(lp, out IPAddress? ip, out string? ifName))
            {
                ApplyDetectedState(network, ip, ifName);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidWanMonitor] Error en OnAvailable VPN: {ex.Message}");
        }
    }

    private void HandleVpnLinkPropertiesChanged(Network network, LinkProperties linkProperties)
    {
        lock (_sync)
        {
            if (!_isMonitoring)
                return;
        }

        if (TryExtractTailscaleFromLinkProperties(linkProperties, out IPAddress? ip, out string? ifName))
        {
            ApplyDetectedState(network, ip, ifName);
        }
        else
        {
            bool isTracked;
            lock (_sync)
            {
                isTracked = _currentVpnNetwork is not null && _currentVpnNetwork.Equals(network);
            }

            if (isTracked)
            {
                ApplyDetectedState(null, null, null);
            }
        }
    }

    private void HandleVpnLost(Network network)
    {
        bool shouldRescan;
        lock (_sync)
        {
            if (!_isMonitoring)
                return;

            shouldRescan = _currentVpnNetwork is null || _currentVpnNetwork.Equals(network);
        }

        if (shouldRescan)
        {
            RefreshNow();
        }
    }

    private void ApplyDetectedState(Network? network, IPAddress? ip, string? interfaceName)
    {
        bool changed;
        lock (_sync)
        {
            bool nextActive = ip is not null;
            changed = IsVpnActive != nextActive ||
                      !Equals(LocalWanIp, ip) ||
                      !string.Equals(InterfaceName, interfaceName, StringComparison.OrdinalIgnoreCase);

            _currentVpnNetwork = nextActive ? network : null;
            IsVpnActive = nextActive;
            LocalWanIp = ip;
            InterfaceName = interfaceName;
        }

        if (changed)
        {
            System.Diagnostics.Debug.WriteLine(
                ip is not null
                    ? $"[AndroidWanMonitor] Túnel Tailscale ACTIVO: {ip} ({interfaceName ?? "tun0"})"
                    : "[AndroidWanMonitor] Túnel Tailscale INACTIVO.");
            WanStateChanged?.Invoke(ip, interfaceName);
        }
    }

    private static bool TryExtractTailscaleFromLinkProperties(
        LinkProperties? lp,
        out IPAddress? ip,
        out string? interfaceName)
    {
        ip = null;
        interfaceName = lp?.InterfaceName;

        if (lp?.LinkAddresses is null)
            return false;

        foreach (LinkAddress linkAddr in lp.LinkAddresses)
        {
            if (linkAddr.Address is not global::Java.Net.Inet4Address ipv4)
                continue;

            string? hostAddress = ipv4.HostAddress;
            if (string.IsNullOrWhiteSpace(hostAddress))
                continue;

            if (IPAddress.TryParse(hostAddress, out IPAddress? parsed) && IsTailscaleCgnatIpv4(parsed))
            {
                ip = parsed;
                interfaceName = string.IsNullOrWhiteSpace(lp.InterfaceName) ? "tun0" : lp.InterfaceName;
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractTailscaleFromSystemInterfaces(
        out IPAddress? ip,
        out string? interfaceName)
    {
        ip = null;
        interfaceName = null;

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    if (IsTailscaleCgnatIpv4(uni.Address))
                    {
                        ip = uni.Address;
                        interfaceName = nic.Name;
                        return true;
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool IsTailscaleCgnatIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] b = ip.GetAddressBytes();
        // Rango CGNAT Tailscale: 100.64.0.0/10 (100.64.0.0 - 100.127.255.255)
        return b[0] == 100 && (b[1] & 0xC0) == 0x40;
    }

    public void Dispose() => StopMonitoring();

    private sealed class VpnNetworkCallback : ConnectivityManager.NetworkCallback
    {
        private readonly AndroidWanNetworkMonitorService _owner;

        public VpnNetworkCallback(AndroidWanNetworkMonitorService owner)
        {
            _owner = owner;
        }

        public override void OnAvailable(Network network)
        {
            base.OnAvailable(network);
            _owner.HandleVpnAvailable(network);
        }

        public override void OnLinkPropertiesChanged(Network network, LinkProperties linkProperties)
        {
            base.OnLinkPropertiesChanged(network, linkProperties);
            _owner.HandleVpnLinkPropertiesChanged(network, linkProperties);
        }

        public override void OnLost(Network network)
        {
            base.OnLost(network);
            _owner.HandleVpnLost(network);
        }
    }
}
