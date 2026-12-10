using System.Net.Sockets;
using Android.Content;
using Android.Net;
using Android.OS;
using SICOTAM.Services;

namespace SICOTAM.Platforms.Android;

public sealed class AndroidWifiNetworkMonitorService : IWifiNetworkMonitorService
{
    private readonly object _sync = new();
    private ConnectivityManager? _connectivityManager;
    private WifiNetworkCallback? _callback;
    private Network? _currentWifiNetwork;
    private bool _isMonitoring;

    public event Action<bool>? WifiReady;
    public event Action? WifiLost;

    public bool IsWifiBound { get; private set; }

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
                System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] No se pudo obtener ConnectivityManager.");
                return;
            }

            // Solicitar Wi-Fi explícitamente SIN exigir Internet (clave para Harris / repetidor LAN + 4G/5G simultáneo)
            using var builder = new NetworkRequest.Builder();
            builder.AddTransportType(TransportType.Wifi);
            builder.RemoveCapability(NetCapability.Internet);

            using NetworkRequest? request = builder.Build();
            if (request is null)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] No se pudo construir NetworkRequest.");
                return;
            }

            _callback = new WifiNetworkCallback(this);
            try
            {
                // RequestNetwork mantiene viva la interfaz Wi-Fi táctica aunque existan datos móviles activos
                _connectivityManager.RequestNetwork(request, _callback);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AndroidWifiMonitor] RequestNetwork falló ({ex.Message}), usando RegisterNetworkCallback.");
                _connectivityManager.RegisterNetworkCallback(request, _callback);
            }

            _isMonitoring = true;
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Monitoreo Wi-Fi táctico iniciado.");
        }
    }

    public void StopMonitoring()
    {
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
                System.Diagnostics.Debug.WriteLine($"[AndroidWifiMonitor] Error al detener callback: {ex.Message}");
            }

            _currentWifiNetwork = null;
            IsWifiBound = false;
            _callback?.Dispose();
            _callback = null;
            _isMonitoring = false;
        }
    }

    public bool TryBindSocketToWifi(Socket socket)
    {
        if (socket is null || !OperatingSystem.IsAndroidVersionAtLeast(23))
            return false;

        Network? wifiNetwork;
        lock (_sync)
        {
            wifiNetwork = _currentWifiNetwork;
        }

        if (wifiNetwork is null)
        {
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] No hay red Wi-Fi activa para BindSocket.");
            return false;
        }

        try
        {
            int rawFd = socket.Handle.ToInt32();
            using ParcelFileDescriptor? dupPfd = ParcelFileDescriptor.FromFd(rawFd);
            if (dupPfd?.FileDescriptor is null)
                return false;

            wifiNetwork.BindSocket(dupPfd.FileDescriptor);
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Socket UDP amarrado individualmente a Wi-Fi (Network.BindSocket).");
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidWifiMonitor] Error en Network.BindSocket: {ex.Message}");
            return false;
        }
    }

    private void HandleWifiAvailable(Network network)
    {
        bool shouldNotify = false;

        lock (_sync)
        {
            if (!_isMonitoring)
                return;

            bool isNewNetwork = _currentWifiNetwork is null || !_currentWifiNetwork.Equals(network);
            if (isNewNetwork || !IsWifiBound)
            {
                _currentWifiNetwork = network;
                IsWifiBound = true;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Wi-Fi táctico disponible para enlace por socket.");
            WifiReady?.Invoke(true);
        }
    }

    private void HandleLinkPropertiesChanged(Network network)
    {
        bool shouldNotify = false;

        lock (_sync)
        {
            if (!_isMonitoring)
                return;

            if (_currentWifiNetwork is null || _currentWifiNetwork.Equals(network))
            {
                _currentWifiNetwork = network;
                IsWifiBound = true;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            WifiReady?.Invoke(false);
        }
    }

    private void HandleWifiLost(Network network)
    {
        bool shouldNotify = false;

        lock (_sync)
        {
            if (_currentWifiNetwork is not null && _currentWifiNetwork.Equals(network))
            {
                _currentWifiNetwork = null;
                IsWifiBound = false;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Wi-Fi táctico perdido.");
            WifiLost?.Invoke();
        }
    }

    public void Dispose()
    {
        StopMonitoring();
    }

    private sealed class WifiNetworkCallback : ConnectivityManager.NetworkCallback
    {
        private readonly AndroidWifiNetworkMonitorService _owner;

        public WifiNetworkCallback(AndroidWifiNetworkMonitorService owner)
        {
            _owner = owner;
        }

        public override void OnAvailable(Network network)
        {
            base.OnAvailable(network);
            _owner.HandleWifiAvailable(network);
        }

        public override void OnLinkPropertiesChanged(Network network, LinkProperties linkProperties)
        {
            base.OnLinkPropertiesChanged(network, linkProperties);
            _owner.HandleLinkPropertiesChanged(network);
        }

        public override void OnLost(Network network)
        {
            base.OnLost(network);
            _owner.HandleWifiLost(network);
        }
    }
}