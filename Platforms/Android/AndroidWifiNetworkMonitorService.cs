using Android.Content;
using Android.Net;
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

            // Solicitar Wi-Fi explícitamente SIN exigir Internet (clave para Harris / repetidor LAN)
            using var builder = new NetworkRequest.Builder();
            builder.AddTransportType(TransportType.Wifi);
            builder.RemoveCapability(NetCapability.Internet);

            NetworkRequest? request = builder.Build();
            if (request is null)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] No se pudo construir NetworkRequest.");
                return;
            }

            _callback = new WifiNetworkCallback(this);
            _connectivityManager.RegisterNetworkCallback(request, _callback);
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

            BindProcessInternal(null);
            _currentWifiNetwork = null;
            IsWifiBound = false;
            _callback?.Dispose();
            _callback = null;
            _isMonitoring = false;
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
                BindProcessInternal(network);
                IsWifiBound = true;
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Wi-Fi disponible y proceso enlazado (BindProcessToNetwork).");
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
                if (!IsWifiBound)
                {
                    BindProcessInternal(network);
                    IsWifiBound = true;
                }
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
                BindProcessInternal(null);
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            System.Diagnostics.Debug.WriteLine("[AndroidWifiMonitor] Wi-Fi perdido. Proceso desenlazado.");
            WifiLost?.Invoke();
        }
    }

    private void BindProcessInternal(Network? network)
    {
        if (_connectivityManager is null)
            return;

        if (OperatingSystem.IsAndroidVersionAtLeast(23))
        {
            bool bound = _connectivityManager.BindProcessToNetwork(network);
            System.Diagnostics.Debug.WriteLine(
                network is not null
                    ? $"[AndroidWifiMonitor] BindProcessToNetwork(WiFi) = {bound}"
                    : $"[AndroidWifiMonitor] BindProcessToNetwork(null) = {bound}");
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