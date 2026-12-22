using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SICOTAM.Models;
using SICOTAM.Services;

namespace SICOTAM.Protocol.Nmea;

public sealed class HarrisNmeaListener : IHarrisNmeaListener
{
    private static readonly TimeSpan AltitudeCacheTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RejectLogThrottle = TimeSpan.FromSeconds(15);

    private readonly ItdlNetworkOptions _options;
    private readonly INetworkSettingsService _networkSettings;
    private readonly IPlanComnsRegistry _registry;
    private readonly IWifiNetworkMonitorService _wifiMonitor;
    private readonly ITacticalLogService _logService;
    private readonly object _sync = new();

    private readonly ConcurrentDictionary<string, (double AltitudeMeters, DateTime Utc)> _altitudeCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, DateTime> _lastRejectLogUtc =
        new(StringComparer.OrdinalIgnoreCase);

    private UdpClient? _udpClient;
    private CancellationTokenSource? _receiveCts;
    private bool _enabled;
    private int _boundPort;

    public event Action<TacticalNode, HarrisNmeaFix>? PositionDecoded;

    public bool IsListening { get; private set; }
    public int ListeningPort => IsListening && _boundPort > 0
        ? _boundPort
        : (_options.HarrisNmeaPort > 0 ? _options.HarrisNmeaPort : PreferencesNetworkSettingsService.DefaultHarrisNmeaPort);

    public HarrisNmeaListener(
        ItdlNetworkOptions options,
        INetworkSettingsService networkSettings,
        IPlanComnsRegistry registry,
        IWifiNetworkMonitorService wifiMonitor,
        ITacticalLogService logService)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _networkSettings = networkSettings ?? throw new ArgumentNullException(nameof(networkSettings));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _wifiMonitor = wifiMonitor ?? throw new ArgumentNullException(nameof(wifiMonitor));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        _wifiMonitor.WifiReady += OnWifiReady;
        _wifiMonitor.WifiLost += OnWifiLost;
        _networkSettings.SettingsChanged += OnNetworkSettingsChanged;
    }

    public Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _enabled = true;
            _networkSettings.LoadIntoOptions();

            if (OperatingSystem.IsAndroid() && !_wifiMonitor.IsWifiBound)
            {
                _logService.Log("NMEA", $"Listener Harris en espera de Wi-Fi táctico (UDP {ListeningPort})");
                return Task.FromResult(false);
            }

            return Task.FromResult(OpenSocketInternal(cancellationToken));
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _enabled = false;
            CloseSocketInternal();
        }
    }

    private void OnNetworkSettingsChanged()
    {
        lock (_sync)
        {
            if (!_enabled)
                return;

            int desiredPort = _options.HarrisNmeaPort > 0
                ? _options.HarrisNmeaPort
                : PreferencesNetworkSettingsService.DefaultHarrisNmeaPort;

            if (IsListening && _boundPort == desiredPort)
                return;

            if (OperatingSystem.IsAndroid() && !_wifiMonitor.IsWifiBound)
                return;

            int previousPort = _boundPort;
            if (OpenSocketInternal(CancellationToken.None) && previousPort > 0 && previousPort != desiredPort)
            {
                _logService.Log("NMEA", $"Puerto Harris NMEA actualizado en caliente: :{previousPort} -> :{desiredPort}");
            }
        }
    }

    private void OnWifiReady(bool forceRestart)
    {
        lock (_sync)
        {
            if (!_enabled)
                return;

            int desiredPort = _options.HarrisNmeaPort > 0
                ? _options.HarrisNmeaPort
                : PreferencesNetworkSettingsService.DefaultHarrisNmeaPort;

            if (!forceRestart && IsListening && _boundPort == desiredPort)
                return;

            OpenSocketInternal(CancellationToken.None);
        }
    }

    private void OnWifiLost()
    {
        lock (_sync)
        {
            if (IsListening)
            {
                CloseSocketInternal();
                _logService.Log("NMEA", "Listener Harris pausado por pérdida de Wi-Fi táctico.");
            }
        }
    }

    private bool OpenSocketInternal(CancellationToken cancellationToken)
    {
        CloseSocketInternal();

        int port = _options.HarrisNmeaPort > 0
            ? _options.HarrisNmeaPort
            : PreferencesNetworkSettingsService.DefaultHarrisNmeaPort;

        try
        {
            var client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.EnableBroadcast = true;

            if (OperatingSystem.IsWindows())
            {
                client.ExclusiveAddressUse = false;
            }

            // Amarrar el socket individualmente al Wi-Fi táctico en Android
            _wifiMonitor.TryBindSocketToWifi(client.Client);

            client.Client.Bind(new IPEndPoint(IPAddress.Any, port));

            _udpClient = client;
            _receiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _boundPort = port;
            IsListening = true;

            _ = Task.Run(() => ReceiveLoopAsync(client, _receiveCts.Token));
            _logService.Log("NMEA", $"Escuchando NMEA Harris en UDP :{port}");
            return true;
        }
        catch (Exception ex)
        {
            CloseSocketInternal();
            _logService.Log("NMEA-ERR", $"No se pudo abrir UDP :{port}: {ex.Message}");
            return false;
        }
    }

    private void CloseSocketInternal()
    {
        IsListening = false;
        _boundPort = 0;

        try { _receiveCts?.Cancel(); } catch { }
        try { _receiveCts?.Dispose(); } catch { }
        _receiveCts = null;

        if (_udpClient is not null)
        {
            try { _udpClient.Close(); } catch { }
            try { _udpClient.Dispose(); } catch { }
            _udpClient = null;
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0)
                    continue;

                string senderIp = result.RemoteEndPoint.Address.MapToIPv4().ToString();
                ProcessDatagram(result.Buffer, senderIp);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HarrisNmeaListener] Error UDP: {ex.Message}");
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    private void ProcessDatagram(byte[] buffer, string senderIp)
    {
        if (!_registry.IsPlanLoaded)
            return;

        bool ipAuthorized = _registry.IsAuthorizedRadioIp(senderIp) ||
                            _registry.GetMissionKeyForIp(senderIp) is not null;

        if (!ipAuthorized)
        {
            LogRejectedThrottled($"IP:{senderIp}", $"NMEA rechazado: IP {senderIp} fuera del Plan CSV.");
            return;
        }

        HarrisNmeaParseResult parsed = HarrisNmeaParser.Parse(buffer, senderIp);
        if (!parsed.Success || parsed.Fix is null)
            return;

        HarrisNmeaFix fix = parsed.Fix;

        TacticalNode? node = !string.IsNullOrWhiteSpace(fix.NameCpa)
            ? _registry.GetNodeByNameCpa(fix.NameCpa)
            : _registry.GetNodeByIpRadio(senderIp);

        if (node is null)
        {
            string label = string.IsNullOrWhiteSpace(fix.NameCpa) ? senderIp : fix.NameCpa;
            LogRejectedThrottled($"CPA:{label}", $"NMEA descartado: NameCpa '{label}' no figura en el Plan CSV.");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (fix.AltitudeMeters.HasValue)
        {
            _altitudeCache[node.NameCpa] = (fix.AltitudeMeters.Value, nowUtc);
        }
        else if (_altitudeCache.TryGetValue(node.NameCpa, out var cached) &&
                 (nowUtc - cached.Utc) <= AltitudeCacheTtl)
        {
            fix = fix with { AltitudeMeters = cached.AltitudeMeters };
        }

        if (string.IsNullOrWhiteSpace(fix.NameCpa))
        {
            fix = fix with { NameCpa = node.NameCpa };
        }

        PositionDecoded?.Invoke(node, fix);
    }

    private void LogRejectedThrottled(string key, string message)
    {
        DateTime now = DateTime.UtcNow;
        if (_lastRejectLogUtc.TryGetValue(key, out DateTime last) && (now - last) < RejectLogThrottle)
            return;

        _lastRejectLogUtc[key] = now;
        _logService.Log("NMEA-SEC", message);
    }

    public void Dispose()
    {
        _wifiMonitor.WifiReady -= OnWifiReady;
        _wifiMonitor.WifiLost -= OnWifiLost;
        _networkSettings.SettingsChanged -= OnNetworkSettingsChanged;
        Stop();
    }
}