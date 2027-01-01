using System.Collections.Concurrent;
using System.Net;
using Google.Protobuf;
using Itzamna.Itdl;
using SICOTAM.Models;
using SICOTAM.Services;

namespace SICOTAM.Protocol;

public sealed class ItdlDataLinkController : IItdlController
{
    private static readonly TimeSpan HeartbeatLogInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TrackLogInterval = TimeSpan.FromSeconds(10);

    private readonly IItdlNetworkTransport _rfTransport;
    private readonly IItdlWanTransport _wanTransport;
    private readonly IItdlFrameBuilder _frameBuilder;
    private readonly IItdlFrameParser _frameParser;
    private readonly IPlanComnsRegistry _registry;
    private readonly ItdlNetworkOptions _options;
    private readonly INetworkSettingsService _networkSettings;
    private readonly IWifiNetworkMonitorService _wifiMonitor;
    private readonly IWanNetworkMonitorService _wanMonitor;
    private readonly IItdlBackgroundService _backgroundService;
    private readonly ITacticalLogService _logService;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    // Tabla en RAM de nodos activos indexada por id_tactico (hex 32 B)
    private readonly ConcurrentDictionary<string, ActiveNodeState> _onlineNodes =
        new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _heartbeatCts;
    private CancellationTokenSource? _presenceSweepCts;
    private bool _autoReconnectEnabled;
    private bool _isBftTransmitting;

    private string _activeMulticastAddress = string.Empty;
    private int _activeRfPort;
    private int _activeWanPort;
    private int _activeMulticastTtl;
    private int _activeHeartbeatIntervalMs;

    private string? _activeCotIdHex;
    private DateTime _wanConnectedSinceUtc = DateTime.MinValue;
    private DateTime _lastActiveCotHeartbeatUtc = DateTime.MinValue;
    private bool _isCotHeartbeatLost;

    private int _rxHeartbeatCounter;
    private DateTime _lastHbLogUtc = DateTime.MinValue;
    private int _rxTrackCounter;
    private DateTime _lastTrackLogUtc = DateTime.MinValue;

    public event Action<string>? StatusChanged;
    public event Action<string, string, byte[]>? HeartbeatReceived;
    public event Action<IReadOnlyList<ActiveNodeState>>? OnlineNodesChanged;
    public event Action<string, string, TacticalChat>? ChatReceived;
    public event Action<string, TacticalChat>? ChatSent;
    public event Action<TacticalTrack, string>? TrackReceived;
    public event Action<PointOfInterest, string>? PoiReceived;
    public event Action<AreaOfInterest, string>? AoiReceived;
    public event Action<bool, string?>? CotHeartbeatAlertChanged;

    public ItdlLinkMode ActiveLinkMode { get; private set; } = ItdlLinkMode.Rf;
    public int ActiveWanHubIndex { get; private set; } = 1;
    public string? ActiveCotName { get; private set; }
    public string? ActiveCotIpWan { get; private set; }
    public bool IsCotHeartbeatLost => Volatile.Read(ref _isCotHeartbeatLost);

    public bool IsRunning => ActiveLinkMode == ItdlLinkMode.Wan
        ? _wanTransport.IsRunning
        : _rfTransport.IsRunning;

    public bool IsBftTransmitting => Volatile.Read(ref _isBftTransmitting);
    public string? LocalIpHost { get; private set; }
    public string? LocalIpWan { get; private set; }
    public string? LocalActiveIp => ActiveLinkMode == ItdlLinkMode.Wan ? LocalIpWan : LocalIpHost;
    public string? LocalNameCpa { get; private set; }
    public byte[]? LocalIdTactico { get; private set; }

    public ItdlDataLinkController(
        IItdlNetworkTransport rfTransport,
        IItdlWanTransport wanTransport,
        IItdlFrameBuilder frameBuilder,
        IItdlFrameParser frameParser,
        IPlanComnsRegistry registry,
        ItdlNetworkOptions options,
        INetworkSettingsService networkSettings,
        IWifiNetworkMonitorService wifiMonitor,
        IWanNetworkMonitorService wanMonitor,
        IItdlBackgroundService backgroundService,
        ITacticalLogService logService)
    {
        _rfTransport = rfTransport ?? throw new ArgumentNullException(nameof(rfTransport));
        _wanTransport = wanTransport ?? throw new ArgumentNullException(nameof(wanTransport));
        _frameBuilder = frameBuilder ?? throw new ArgumentNullException(nameof(frameBuilder));
        _frameParser = frameParser ?? throw new ArgumentNullException(nameof(frameParser));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _networkSettings = networkSettings ?? throw new ArgumentNullException(nameof(networkSettings));
        _wifiMonitor = wifiMonitor ?? throw new ArgumentNullException(nameof(wifiMonitor));
        _wanMonitor = wanMonitor ?? throw new ArgumentNullException(nameof(wanMonitor));
        _backgroundService = backgroundService ?? throw new ArgumentNullException(nameof(backgroundService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        ActiveLinkMode = _options.ActiveLinkMode;
        ActiveWanHubIndex = _options.SelectedWanHubIndex == 2 ? 2 : 1;

        _rfTransport.DatagramReceived += OnRfDatagramReceived;
        _rfTransport.TransportError += msg =>
        {
            _logService.Log("RED-ERR", msg);
            StatusChanged?.Invoke($"[ERROR RF] {msg}");
        };

        _wanTransport.DatagramReceived += OnWanDatagramReceived;
        _wanTransport.TransportError += msg =>
        {
            _logService.Log("WAN-ERR", msg);
            StatusChanged?.Invoke($"[ERROR WAN] {msg}");
        };

        _wifiMonitor.WifiReady += OnWifiReady;
        _wifiMonitor.WifiLost += OnWifiLost;
        _wanMonitor.WanStateChanged += OnWanStateChanged;
        _networkSettings.SettingsChanged += OnNetworkSettingsChanged;
    }

    public IReadOnlyList<ActiveNodeState> GetOnlineNodesSnapshot() =>
        _onlineNodes.Values
            .OrderBy(n => n.NameCpa, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public void SetBftTransmitting(bool isTransmitting)
    {
        bool previous = Volatile.Read(ref _isBftTransmitting);
        Volatile.Write(ref _isBftTransmitting, isTransmitting);

        if (previous != isTransmitting && IsRunning)
        {
            _ = Task.Run(() => TrySendHeartbeatSafeAsync(CancellationToken.None));
        }
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _autoReconnectEnabled = true;
            _networkSettings.LoadIntoOptions();
            StartPresenceSweepIfNeeded();

            if (ActiveLinkMode == ItdlLinkMode.Wan)
            {
                _wifiMonitor.StopMonitoring();
                _backgroundService.Start("Enlace ITDL WAN iniciando. Esperando túnel Tailscale...");
                _wanMonitor.StartMonitoring();
                return await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
            }

            _wanMonitor.StopMonitoring();
            _backgroundService.Start("Enlace ITDL RF iniciando. Esperando red Wi-Fi táctica...");
            _wifiMonitor.StartMonitoring();

            if (!_wifiMonitor.IsWifiBound)
            {
                const string waitMsg = "Monitor Wi-Fi activo. Esperando enlace con la red Wi-Fi táctica...";
                _logService.Log("RED", waitMsg);
                StatusChanged?.Invoke(waitMsg);
                return false;
            }

            return await EnsureRfConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<bool> SetLinkModeAsync(ItdlLinkMode mode, CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (ActiveLinkMode == mode && (!_autoReconnectEnabled || IsRunning))
                return IsRunning;

            // Reinicio atómico: cerrar transporte previo, limpiar presencia y detener monitor del dominio saliente
            StopTransportsOnlyLocked();
            ClearOnlineNodes();
            ClearCotAlertLocked();

            if (mode == ItdlLinkMode.Wan)
                _wifiMonitor.StopMonitoring();
            else
                _wanMonitor.StopMonitoring();

            ActiveLinkMode = mode;
            _options.ActiveLinkMode = mode;

            _logService.Log("ENLACE", mode == ItdlLinkMode.Wan
                ? "Cambio atómico a modo SOLO WAN (:5006 Tailscale)."
                : "Cambio atómico a modo SOLO RF (:5005 Harris ANW2C).");

            if (!_autoReconnectEnabled)
            {
                StatusChanged?.Invoke(mode == ItdlLinkMode.Wan
                    ? "Modo SOLO WAN seleccionado."
                    : "Modo SOLO RF seleccionado.");
                return false;
            }

            if (mode == ItdlLinkMode.Wan)
            {
                _wanMonitor.StartMonitoring();
                return await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
            }

            _wifiMonitor.StartMonitoring();
            return await EnsureRfConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<bool> SetWanHubAsync(int hubIndex, CancellationToken cancellationToken = default)
    {
        int normalized = hubIndex == 2 ? 2 : 1;
        TacticalNode? hubNode = _registry.GetWanHubNode(normalized);

        if (hubNode is null || string.IsNullOrWhiteSpace(hubNode.IpWan) || !IPAddress.TryParse(hubNode.IpWan, out _))
        {
            string label = normalized == 2 ? "COT SECUNDARIO (WAN_HUB_2)" : "COT PRINCIPAL (WAN_HUB_1)";
            string err = $"{label} no está definido en el Plan CSV activo.";
            _logService.Log("WAN-ERR", err);
            StatusChanged?.Invoke(err);
            return false;
        }

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ActiveWanHubIndex = normalized;
            _options.SelectedWanHubIndex = normalized;
            _wanConnectedSinceUtc = DateTime.UtcNow;
            _lastActiveCotHeartbeatUtc = DateTime.MinValue;
            ClearCotAlertLocked();

            string label = normalized == 2 ? "COT SECUNDARIO" : "COT PRINCIPAL";
            _logService.Log("WAN", $"Destino seleccionado manualmente: {label} -> {hubNode.NameCpa} ({hubNode.IpWan}:{_options.WanPort})");

            if (ActiveLinkMode != ItdlLinkMode.Wan || !_autoReconnectEnabled)
            {
                ActiveCotName = hubNode.NameCpa;
                ActiveCotIpWan = hubNode.IpWan;
                _activeCotIdHex = hubNode.IdTactico is { Length: > 0 }
                    ? Convert.ToHexString(hubNode.IdTactico)
                    : null;
                StatusChanged?.Invoke($"{label} preseleccionado: {hubNode.NameCpa} ({hubNode.IpWan})");
                return true;
            }

            int wanPort = _options.WanPort > 0 ? _options.WanPort : ItdlConstants.DefaultWanPort;
            if (_wanTransport.IsRunning &&
                _activeWanPort == wanPort &&
                !string.IsNullOrEmpty(LocalIpWan) &&
                IPAddress.TryParse(hubNode.IpWan, out IPAddress? nextCotIp) &&
                _wanTransport.UpdateTargetCot(nextCotIp, wanPort))
            {
                ActiveCotName = hubNode.NameCpa;
                ActiveCotIpWan = hubNode.IpWan;
                _activeCotIdHex = hubNode.IdTactico is { Length: > 0 }
                    ? Convert.ToHexString(hubNode.IdTactico)
                    : null;

                string cotTag = normalized == 2 ? "COT SEC" : "COT PRIN";
                _backgroundService.UpdateStatus(
                    $"ITDL WAN ACTIVO: {LocalNameCpa} ({LocalIpWan}) -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort})");
                StatusChanged?.Invoke(
                    $"ITDL WAN redirigido en caliente -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort})");

                _ = Task.Run(() => TrySendHeartbeatSafeAsync(CancellationToken.None));
                return true;
            }

            return await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void Stop()
    {
        _autoReconnectEnabled = false;
        _wifiMonitor.StopMonitoring();
        _wanMonitor.StopMonitoring();
        StopPresenceSweepAndClear();

        _lifecycleLock.Wait();
        try
        {
            StopTransportsOnlyLocked();
            ClearCotAlertLocked();
        }
        finally
        {
            _lifecycleLock.Release();
        }

        _backgroundService.Stop();
        _logService.Log("RED", "Enlace ITDL detenido.");
        StatusChanged?.Invoke("Enlace ITDL detenido.");
    }

    private void OnNetworkSettingsChanged()
    {
        _networkSettings.LoadIntoOptions();
        SweepExpiredNodes();

        if (!_autoReconnectEnabled)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await _lifecycleLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (!_autoReconnectEnabled || !IsRunning)
                        return;

                    bool needsTransportRestart = ActiveLinkMode == ItdlLinkMode.Wan
                        ? _activeWanPort != _options.WanPort
                        : (!string.Equals(_activeMulticastAddress, _options.MulticastAddress, StringComparison.OrdinalIgnoreCase) ||
                           _activeRfPort != _options.Port ||
                           _activeMulticastTtl != _options.MulticastTtl);

                    bool needsHeartbeatRestart = _activeHeartbeatIntervalMs != _options.HeartbeatIntervalMs;

                    if (!needsTransportRestart && needsHeartbeatRestart)
                    {
                        RestartHeartbeatLoopLocked(CancellationToken.None);
                        _logService.Log(
                            "RED",
                            $"Heartbeat ITDL actualizado en caliente: {_options.HeartbeatIntervalMs} ms | Timeout presencia: {_options.PresenceTimeoutSeconds} s");
                        return;
                    }

                    if (needsTransportRestart)
                    {
                        bool restarted = ActiveLinkMode == ItdlLinkMode.Wan
                            ? await EnsureWanConnectedLockedAsync(forceRestart: true, CancellationToken.None).ConfigureAwait(false)
                            : await EnsureRfConnectedLockedAsync(forceRestart: true, CancellationToken.None).ConfigureAwait(false);

                        if (restarted)
                        {
                            _logService.Log(
                                ActiveLinkMode == ItdlLinkMode.Wan ? "WAN" : "RED",
                                ActiveLinkMode == ItdlLinkMode.Wan
                                    ? $"Red ITDL WAN reconfigurada en caliente -> {ActiveCotIpWan}:{_options.WanPort} (HB {_options.HeartbeatIntervalMs} ms, Timeout {_options.PresenceTimeoutSeconds} s)"
                                    : $"Red ITDL RF reconfigurada en caliente -> {_options.MulticastAddress}:{_options.Port} (TTL {_options.MulticastTtl}, HB {_options.HeartbeatIntervalMs} ms, Timeout {_options.PresenceTimeoutSeconds} s)");
                        }
                    }
                }
                finally
                {
                    _lifecycleLock.Release();
                }
            }
            catch (Exception ex)
            {
                _logService.Log("RED-ERR", $"Error aplicando configuración de red en caliente: {ex.Message}");
            }
        });
    }

    private void OnWifiReady(bool forceRestart)
    {
        if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Rf)
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_autoReconnectEnabled && ActiveLinkMode == ItdlLinkMode.Rf)
                {
                    await EnsureRfConnectedLockedAsync(forceRestart, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logService.Log("RED-ERR", $"Error al reconectar Wi-Fi: {ex.Message}");
            }
            finally
            {
                _lifecycleLock.Release();
            }
        });
    }

    private void OnWifiLost()
    {
        if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Rf)
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ActiveLinkMode == ItdlLinkMode.Rf && (_rfTransport.IsRunning || !string.IsNullOrEmpty(LocalIpHost)))
                {
                    StopTransportsOnlyLocked();
                    _backgroundService.UpdateStatus("Wi-Fi desconectado. Esperando reconexión...");
                    const string lostMsg = "Wi-Fi desconectado. Enlace ITDL RF pausado en espera de reconexión...";
                    _logService.Log("RED", lostMsg);
                    StatusChanged?.Invoke(lostMsg);
                }
            }
            finally
            {
                _lifecycleLock.Release();
            }
        });
    }

    private void OnWanStateChanged(IPAddress? wanIp, string? interfaceName)
    {
        if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Wan)
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Wan)
                    return;

                if (wanIp is null)
                {
                    if (_wanTransport.IsRunning || !string.IsNullOrEmpty(LocalIpWan))
                    {
                        StopTransportsOnlyLocked();
                        ClearCotAlertLocked();
                        _backgroundService.UpdateStatus("Tailscale desconectado. Esperando túnel VPN...");
                        const string lostMsg = "Túnel Tailscale caído. Enlace ITDL WAN en espera...";
                        _logService.Log("WAN", lostMsg);
                        StatusChanged?.Invoke(lostMsg);
                    }
                    return;
                }

                await EnsureWanConnectedLockedAsync(forceRestart: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logService.Log("WAN-ERR", $"Error procesando cambio de Tailscale ({interfaceName ?? "tun0"}): {ex.Message}");
            }
            finally
            {
                _lifecycleLock.Release();
            }
        });
    }

    private async Task<bool> EnsureRfConnectedLockedAsync(bool forceRestart, CancellationToken cancellationToken)
    {
        if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Rf)
            return false;

        if (!_wifiMonitor.IsWifiBound)
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            _backgroundService.UpdateStatus("Esperando enlace con red Wi-Fi táctica...");
            return false;
        }

        var localIps = _rfTransport.GetAvailableIpv4Addresses();
        if (localIps.Count == 0)
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            _backgroundService.UpdateStatus("Sin dirección IPv4 activa en Wi-Fi...");
            const string noIpMsg = "Sin dirección IPv4 activa en Wi-Fi. Esperando asignación...";
            _logService.Log("RED", noIpMsg);
            StatusChanged?.Invoke(noIpMsg);
            return false;
        }

        IPAddress? matchedIp = null;
        foreach (var ip in localIps)
        {
            // Mapa 1 exclusivo RF (ip_host)
            if (_registry.GetMissionKeyForIp(ip.ToString()) is not null)
            {
                matchedIp = ip;
                break;
            }
        }

        if (matchedIp is null)
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            string detected = string.Join(", ", localIps.Select(ip => ip.ToString()));
            _backgroundService.UpdateStatus("IP local RF no autorizada en el Plan CSV.");
            string unauthMsg = $"IP local RF ({detected}) no está en el Plan de Comunicaciones.";
            _logService.Log("RED-ERR", unauthMsg);
            StatusChanged?.Invoke(unauthMsg);
            return false;
        }

        string matchedIpStr = matchedIp.ToString();

        if (!forceRestart && _rfTransport.IsRunning &&
            string.Equals(LocalIpHost, matchedIpStr, StringComparison.OrdinalIgnoreCase) &&
            _activeRfPort == _options.Port &&
            string.Equals(_activeMulticastAddress, _options.MulticastAddress, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        StopTransportsOnlyLocked();

        bool started = await _rfTransport.StartAsync(matchedIp, cancellationToken).ConfigureAwait(false);
        if (!started)
            return false;

        LocalIpHost = matchedIpStr;
        LocalIpWan = null;
        byte[]? myId = _registry.GetIdTacticoForIp(LocalIpHost);
        LocalIdTactico = myId is { Length: > 0 } ? myId.ToArray() : null;
        LocalNameCpa = myId is not null ? _registry.GetNameCpaByIdTactico(myId) : "LOCAL";

        _activeMulticastAddress = _options.MulticastAddress;
        _activeRfPort = _options.Port;
        _activeMulticastTtl = _options.MulticastTtl;
        RestartHeartbeatLoopLocked(cancellationToken);

        _backgroundService.UpdateStatus(
            $"ITDL RF ACTIVO: {LocalNameCpa} ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port}");

        string activeMsg =
            $"ITDL RF ACTIVO ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port} | HB {_options.HeartbeatIntervalMs} ms | TO {_options.PresenceTimeoutSeconds} s";
        _logService.Log("RED", activeMsg);
        StatusChanged?.Invoke(activeMsg);

        return true;
    }

    private async Task<bool> EnsureWanConnectedLockedAsync(bool forceRestart, CancellationToken cancellationToken)
    {
        if (!_autoReconnectEnabled || ActiveLinkMode != ItdlLinkMode.Wan)
            return false;

        IPAddress? localWanIp = _wanMonitor.LocalWanIp;
        if (!_wanMonitor.IsVpnActive || localWanIp is null)
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            ClearCotAlertLocked();
            _backgroundService.UpdateStatus("Esperando túnel Tailscale (100.x.y.z)...");
            const string waitVpnMsg = "Esperando túnel Tailscale activo (100.x.y.z en tun0)...";
            _logService.Log("WAN", waitVpnMsg);
            StatusChanged?.Invoke(waitVpnMsg);
            return false;
        }

        string localWanIpStr = localWanIp.ToString();

        // Mapa 2 exclusivo WAN (ip_wan)
        TacticalNode? localNode = _registry.GetNodeByIpWan(localWanIpStr);
        if (localNode is null || localNode.MissionKey is not { Length: ItdlConstants.KeySizeBytes })
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            ClearCotAlertLocked();
            _backgroundService.UpdateStatus("IP Tailscale no autorizada en el Plan CSV.");
            string unauthMsg = $"IP Tailscale local ({localWanIpStr}) no autorizada en columna ip_wan del Plan CSV.";
            _logService.Log("WAN-ERR", unauthMsg);
            StatusChanged?.Invoke(unauthMsg);
            return false;
        }

        TacticalNode? cotNode = _registry.GetWanHubNode(ActiveWanHubIndex);
        if (cotNode is null || string.IsNullOrWhiteSpace(cotNode.IpWan) ||
            !IPAddress.TryParse(cotNode.IpWan, out IPAddress? cotIp))
        {
            if (IsRunning)
                StopTransportsOnlyLocked();

            ClearCotAlertLocked();
            string cotLabel = ActiveWanHubIndex == 2 ? "WAN_HUB_2" : "WAN_HUB_1";
            _backgroundService.UpdateStatus($"Plan CSV sin {cotLabel} configurado.");
            string noCotMsg = $"No hay {cotLabel} válido en el Plan CSV para enlace Solo WAN.";
            _logService.Log("WAN-ERR", noCotMsg);
            StatusChanged?.Invoke(noCotMsg);
            return false;
        }

        int wanPort = _options.WanPort > 0 ? _options.WanPort : ItdlConstants.DefaultWanPort;

        if (!forceRestart && _wanTransport.IsRunning &&
            string.Equals(LocalIpWan, localWanIpStr, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ActiveCotIpWan, cotNode.IpWan, StringComparison.OrdinalIgnoreCase) &&
            _activeWanPort == wanPort)
        {
            return true;
        }

        StopTransportsOnlyLocked();

        bool started = await _wanTransport.StartAsync(localWanIp, cotIp, wanPort, cancellationToken).ConfigureAwait(false);
        if (!started)
            return false;

        LocalIpHost = null;
        LocalIpWan = localWanIpStr;
        LocalIdTactico = localNode.IdTactico is { Length: > 0 } ? localNode.IdTactico.ToArray() : null;
        LocalNameCpa = localNode.NameCpa;
        ActiveCotName = cotNode.NameCpa;
        ActiveCotIpWan = cotNode.IpWan;
        _activeCotIdHex = cotNode.IdTactico is { Length: > 0 }
            ? Convert.ToHexString(cotNode.IdTactico)
            : null;

        _activeWanPort = wanPort;
        _wanConnectedSinceUtc = DateTime.UtcNow;
        _lastActiveCotHeartbeatUtc = DateTime.MinValue;
        ClearCotAlertLocked();

        RestartHeartbeatLoopLocked(cancellationToken);

        string cotTag = ActiveWanHubIndex == 2 ? "COT SEC" : "COT PRIN";
        _backgroundService.UpdateStatus(
            $"ITDL WAN ACTIVO: {LocalNameCpa} ({LocalIpWan}) -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort})");

        string activeMsg =
            $"ITDL WAN ACTIVO ({LocalIpWan} / {_wanMonitor.InterfaceName ?? "tun0"}) -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort}) | HB {_options.HeartbeatIntervalMs} ms";
        _logService.Log("WAN", activeMsg);
        StatusChanged?.Invoke(activeMsg);

        return true;
    }

    private void RestartHeartbeatLoopLocked(CancellationToken cancellationToken)
    {
        try { _heartbeatCts?.Cancel(); } catch { }
        try { _heartbeatCts?.Dispose(); } catch { }

        _activeHeartbeatIntervalMs = _options.HeartbeatIntervalMs;
        _heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken hbToken = _heartbeatCts.Token;
        _ = Task.Run(() => HeartbeatLoopAsync(hbToken));
    }

    private void StopTransportsOnlyLocked()
    {
        try { _heartbeatCts?.Cancel(); } catch { }
        try { _heartbeatCts?.Dispose(); } catch { }
        _heartbeatCts = null;

        _rfTransport.Stop();
        _wanTransport.Stop();

        LocalIpHost = null;
        LocalIpWan = null;
        LocalNameCpa = null;
        LocalIdTactico = null;
        ActiveCotName = null;
        ActiveCotIpWan = null;
        _activeCotIdHex = null;
        _wanConnectedSinceUtc = DateTime.MinValue;
        _lastActiveCotHeartbeatUtc = DateTime.MinValue;

        _activeMulticastAddress = string.Empty;
        _activeRfPort = 0;
        _activeWanPort = 0;
        _activeMulticastTtl = 0;
        _activeHeartbeatIntervalMs = 0;
    }

    private int BuildLocalStatusCode()
    {
        int flags = (int)NodeStatusFlag.NodeStatusOnline;
        flags |= ActiveLinkMode == ItdlLinkMode.Wan
            ? (int)NodeStatusFlag.NodeStatusWan
            : (int)NodeStatusFlag.NodeStatusRf;

        if (Volatile.Read(ref _isBftTransmitting))
        {
            flags |= (int)NodeStatusFlag.NodeStatusBftTx;
        }

        return flags;
    }

    private bool TryGetActiveLocalCredentials(out byte[] missionKey, out byte[] idTactico)
    {
        missionKey = [];
        idTactico = [];

        if (!IsRunning)
            return false;

        if (ActiveLinkMode == ItdlLinkMode.Wan)
        {
            string? wanIp = LocalIpWan;
            if (string.IsNullOrEmpty(wanIp))
                return false;

            byte[]? mk = _registry.GetMissionKeyForWanIp(wanIp);
            byte[]? id = _registry.GetIdTacticoForWanIp(wanIp);
            if (mk is null || id is null)
                return false;

            missionKey = mk;
            idTactico = id;
            return true;
        }

        string? rfIp = LocalIpHost;
        if (string.IsNullOrEmpty(rfIp))
            return false;

        byte[]? rfMk = _registry.GetMissionKeyForIp(rfIp);
        byte[]? rfId = _registry.GetIdTacticoForIp(rfIp);
        if (rfMk is null || rfId is null)
            return false;

        missionKey = rfMk;
        idTactico = rfId;
        return true;
    }

    private Task<bool> SendFrameViaActiveTransportAsync(byte[] frame, CancellationToken cancellationToken)
    {
        return ActiveLinkMode == ItdlLinkMode.Wan
            ? _wanTransport.SendAsync(frame, cancellationToken)
            : _rfTransport.SendAsync(frame, cancellationToken);
    }

    public async Task<bool> SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetActiveLocalCredentials(out byte[] missionKey, out byte[] myIdTactico))
            return false;

        var hb = new NodeHeartbeat
        {
            IdTactico = ByteString.CopyFrom(myIdTactico),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            StatusCode = BuildLocalStatusCode()
        };

        byte[] payload = hb.ToByteArray();
        byte[] frame = _frameBuilder.BuildFrame(ItdlMessageType.Heartbeat, payload, missionKey);
        if (frame.Length == 0)
            return false;

        return await SendFrameViaActiveTransportAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SendChatAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (!TryGetActiveLocalCredentials(out byte[] missionKey, out byte[] myIdTactico))
        {
            _logService.Log("TX-ERR", "ITDL(MSJ) no enviado: enlace inactivo o sin identidad autorizada.");
            return false;
        }

        var chat = new TacticalChat
        {
            IdTactico = ByteString.CopyFrom(myIdTactico),
            IdMensaje = ByteString.CopyFrom(Guid.NewGuid().ToByteArray(bigEndian: true)),
            Mensaje = text.Trim(),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        byte[] payload = chat.ToByteArray();
        byte[] frame = _frameBuilder.BuildFrame(ItdlMessageType.Chat, payload, missionKey);
        if (frame.Length == 0)
        {
            _logService.Log("TX-ERR", "ITDL(MSJ) error al construir o cifrar trama.");
            return false;
        }

        bool sent = await SendFrameViaActiveTransportAsync(frame, cancellationToken).ConfigureAwait(false);
        if (sent)
        {
            _logService.Log("TX", $"ITDL(MSJ) enviado ({frame.Length} B)");
            ChatSent?.Invoke(LocalNameCpa ?? "LOCAL", chat);
        }
        else
        {
            _logService.Log("TX-ERR", $"ITDL(MSJ) fallo de envío UDP ({frame.Length} B)");
        }

        return sent;
    }

    public Task<bool> SendTrackAsync(TacticalTrack track, CancellationToken cancellationToken = default)
    {
        if (track is null || track.IdTactico.IsEmpty)
            return Task.FromResult(false);

        StampRemitenteIfMissing(track);
        return SendTacticalMessageAsync(ItdlMessageType.Track, "TRK", track, cancellationToken);
    }

    public Task<bool> SendPoiAsync(PointOfInterest poi, CancellationToken cancellationToken = default)
    {
        if (poi is null || poi.IdTactico.IsEmpty)
            return Task.FromResult(false);

        StampRemitenteIfMissing(poi);
        return SendTacticalMessageAsync(ItdlMessageType.Poi, "POI", poi, cancellationToken);
    }

    public Task<bool> SendAoiAsync(AreaOfInterest aoi, CancellationToken cancellationToken = default)
    {
        if (aoi is null || aoi.IdTactico.IsEmpty || aoi.AoiCoordPoligon.IsEmpty)
            return Task.FromResult(false);

        StampRemitenteIfMissing(aoi);
        return SendTacticalMessageAsync(ItdlMessageType.Aoi, "AOI", aoi, cancellationToken);
    }

    public Task<bool> SendBftPositionAsync(TacticalTrack track, CancellationToken cancellationToken = default)
    {
        if (track is null || track.IdTactico.IsEmpty)
            return Task.FromResult(false);

        StampRemitenteIfMissing(track);
        return SendTacticalMessageAsync(ItdlMessageType.Track, "BFT", track, cancellationToken, suppressLogs: true);
    }

    private void StampRemitenteIfMissing(IMessage message)
    {
        byte[]? myIdTactico = LocalIdTactico;
        if (myIdTactico is not { Length: > 0 })
            return;

        switch (message)
        {
            case TacticalTrack track when track.IdTacticoRemitente.IsEmpty:
                track.IdTacticoRemitente = ByteString.CopyFrom(myIdTactico);
                break;

            case PointOfInterest poi when poi.IdTacticoRemitente.IsEmpty:
                poi.IdTacticoRemitente = ByteString.CopyFrom(myIdTactico);
                break;

            case AreaOfInterest aoi when aoi.IdTacticoRemitente.IsEmpty:
                aoi.IdTacticoRemitente = ByteString.CopyFrom(myIdTactico);
                break;
        }
    }

    private async Task<bool> SendTacticalMessageAsync(
        ItdlMessageType messageType,
        string shortTag,
        IMessage message,
        CancellationToken cancellationToken,
        bool suppressLogs = false)
    {
        if (!TryGetActiveLocalCredentials(out byte[] missionKey, out _))
        {
            if (!suppressLogs)
                _logService.Log("TX-ERR", $"ITDL({shortTag}) no enviado: enlace inactivo.");
            return false;
        }

        byte[] payload = message.ToByteArray();
        if (payload.Length == 0)
        {
            if (!suppressLogs)
                _logService.Log("TX-ERR", $"ITDL({shortTag}) error al serializar Protobuf.");
            return false;
        }

        byte[] frame = _frameBuilder.BuildFrame(messageType, payload, missionKey);
        if (frame.Length == 0)
        {
            if (!suppressLogs)
                _logService.Log("TX-ERR", $"ITDL({shortTag}) error al construir o cifrar trama.");
            return false;
        }

        bool sent = await SendFrameViaActiveTransportAsync(frame, cancellationToken).ConfigureAwait(false);
        if (!suppressLogs)
        {
            if (sent)
                _logService.Log("TX", $"ITDL({shortTag}) enviado ({frame.Length} B)");
            else
                _logService.Log("TX-ERR", $"ITDL({shortTag}) fallo de envío UDP ({frame.Length} B)");
        }

        return sent;
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        int intervalMs = Math.Max(ItdlConstants.MinHeartbeatIntervalMs, _options.HeartbeatIntervalMs);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));

        try
        {
            await TrySendHeartbeatSafeAsync(ct).ConfigureAwait(false);

            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await TrySendHeartbeatSafeAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TrySendHeartbeatSafeAsync(CancellationToken ct)
    {
        try
        {
            await SendHeartbeatAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ITDL Tx - HB] Error transitorio al enviar latido: {ex.Message}");
        }
    }

    private void OnRfDatagramReceived(byte[] rawData, string senderIp)
    {
        if (ActiveLinkMode != ItdlLinkMode.Rf)
            return;

        ProcessIncomingDatagram(rawData, senderIp, isWan: false);
    }

    private void OnWanDatagramReceived(byte[] rawData, string senderIp)
    {
        if (ActiveLinkMode != ItdlLinkMode.Wan)
            return;

        ProcessIncomingDatagram(rawData, senderIp, isWan: true);
    }

    private void ProcessIncomingDatagram(byte[] rawData, string senderIp, bool isWan)
    {
        string? localIp = isWan ? LocalIpWan : LocalIpHost;
        if (!string.IsNullOrEmpty(localIp) &&
            string.Equals(senderIp, localIp, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Aislamiento estricto de dominios (Regla #4): RF -> Mapa 1 (ip_host), WAN -> Mapa 2 (ip_wan)
        byte[]? missionKey = isWan
            ? _registry.GetMissionKeyForWanIp(senderIp)
            : _registry.GetMissionKeyForIp(senderIp);

        if (missionKey is null)
        {
            string domain = isWan ? "WAN" : "RF";
            _logService.Log("RX-ERR", $"ITDL({domain}) trama bloqueada (IP {senderIp} fuera de Plan)");
            return;
        }

        ItdlParseResult parsed = _frameParser.Parse(rawData, missionKey);
        if (!parsed.Success)
        {
            _logService.Log("RX-ERR", "ITDL trama rechazada (TAG/AAD inválido)");
            return;
        }

        try
        {
            switch (parsed.MessageType)
            {
                case ItdlMessageType.Heartbeat:
                    {
                        var hb = NodeHeartbeat.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        byte[] idBytes = hb.IdTactico.ToByteArray();
                        if (idBytes.Length == 0 || IsSelfTacticalId(idBytes))
                            break;

                        string idHex = Convert.ToHexString(idBytes);
                        TacticalNode? knownNode = _registry.GetNodeByIdTacticoHex(idHex);
                        string nameCpa = knownNode?.NameCpa ?? "DESCONOCIDO";
                        string role = knownNode?.Role ?? string.Empty;
                        int statusCode = hb.StatusCode != 0
                            ? hb.StatusCode
                            : (int)NodeStatusFlag.NodeStatusOnline;

                        // En WAN Fan-Out el UDP viene del COT Hub; conservar la IP WAN real del nodo si existe en Plan
                        string displayIp = isWan && knownNode is not null && !string.IsNullOrWhiteSpace(knownNode.IpWan)
                            ? knownNode.IpWan
                            : senderIp;

                        if (isWan && !string.IsNullOrEmpty(_activeCotIdHex) &&
                            string.Equals(idHex, _activeCotIdHex, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastActiveCotHeartbeatUtc = DateTime.UtcNow;
                            ClearCotAlertIfRecovered();
                        }

                        RegisterActiveNodeHeartbeat(idHex, nameCpa, role, displayIp, statusCode);
                        RecordHeartbeatLog();
                        HeartbeatReceived?.Invoke(nameCpa, displayIp, idBytes);
                        break;
                    }

                case ItdlMessageType.Chat:
                    {
                        var chat = TacticalChat.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        byte[] idBytes = chat.IdTactico.ToByteArray();
                        if (IsSelfTacticalId(idBytes))
                            break;

                        string nameCpa = _registry.GetNameCpaByIdTactico(idBytes);
                        _logService.Log("RX", $"ITDL(MSJ) recibido ({rawData.Length} B)");
                        ChatReceived?.Invoke(nameCpa, senderIp, chat);
                        break;
                    }

                case ItdlMessageType.Track:
                    {
                        var track = TacticalTrack.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!track.IdTactico.IsEmpty &&
                            !IsSelfTacticalId(track.IdTactico.Span) &&
                            !(isWan && !track.IdTacticoRemitente.IsEmpty && IsSelfTacticalId(track.IdTacticoRemitente.Span)))
                        {
                            RecordTrackLog(rawData.Length);
                            TrackReceived?.Invoke(track, senderIp);
                        }
                        break;
                    }

                case ItdlMessageType.Poi:
                    {
                        var poi = PointOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!poi.IdTactico.IsEmpty &&
                            !(isWan && !poi.IdTacticoRemitente.IsEmpty && IsSelfTacticalId(poi.IdTacticoRemitente.Span)))
                        {
                            _logService.Log("RX", $"ITDL(POI) recibido ({rawData.Length} B)");
                            PoiReceived?.Invoke(poi, senderIp);
                        }
                        break;
                    }

                case ItdlMessageType.Aoi:
                    {
                        var aoi = AreaOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!aoi.IdTactico.IsEmpty &&
                            !(isWan && !aoi.IdTacticoRemitente.IsEmpty && IsSelfTacticalId(aoi.IdTacticoRemitente.Span)))
                        {
                            _logService.Log("RX", $"ITDL(AOI) recibido ({rawData.Length} B)");
                            AoiReceived?.Invoke(aoi, senderIp);
                        }
                        break;
                    }
            }
        }
        catch (Exception ex)
        {
            _logService.Log("RX-ERR", $"Error Protobuf ({parsed.MessageType}): {ex.Message}");
        }
    }

    private bool IsSelfTacticalId(ReadOnlySpan<byte> candidateId)
    {
        byte[]? localId = LocalIdTactico;
        return localId is { Length: > 0 } && candidateId.SequenceEqual(localId);
    }

    private void RecordHeartbeatLog()
    {
        int count = Interlocked.Increment(ref _rxHeartbeatCounter);
        DateTime now = DateTime.UtcNow;
        if ((now - _lastHbLogUtc) >= HeartbeatLogInterval)
        {
            _lastHbLogUtc = now;
            int flushed = Interlocked.Exchange(ref _rxHeartbeatCounter, 0);
            _logService.Log("RX", $"ITDL(HB) latidos autenticados: {Math.Max(count, flushed)}");
        }
    }

    private void RecordTrackLog(int lastFrameBytes)
    {
        int count = Interlocked.Increment(ref _rxTrackCounter);
        DateTime now = DateTime.UtcNow;
        if ((now - _lastTrackLogUtc) >= TrackLogInterval)
        {
            _lastTrackLogUtc = now;
            int flushed = Interlocked.Exchange(ref _rxTrackCounter, 0);
            _logService.Log("RX", $"ITDL(TRK) recibidos: {Math.Max(count, flushed)} (última {lastFrameBytes} B)");
        }
    }

    private void RegisterActiveNodeHeartbeat(
        string idTacticoHex,
        string nameCpa,
        string role,
        string senderIp,
        int statusCode)
    {
        DateTime nowUtc = DateTime.UtcNow;
        var nextState = new ActiveNodeState(idTacticoHex, nameCpa, role, senderIp, statusCode, nowUtc);

        bool changed = false;
        _onlineNodes.AddOrUpdate(
            idTacticoHex,
            _ =>
            {
                changed = true;
                return nextState;
            },
            (_, existing) =>
            {
                if (!string.Equals(existing.NameCpa, nextState.NameCpa, StringComparison.Ordinal) ||
                    !string.Equals(existing.LastIp, nextState.LastIp, StringComparison.OrdinalIgnoreCase) ||
                    existing.StatusCode != nextState.StatusCode)
                {
                    changed = true;
                }

                return nextState;
            });

        if (changed)
        {
            OnlineNodesChanged?.Invoke(GetOnlineNodesSnapshot());
        }
    }

    private void StartPresenceSweepIfNeeded()
    {
        if (_presenceSweepCts is not null && !_presenceSweepCts.IsCancellationRequested)
            return;

        var cts = new CancellationTokenSource();
        _presenceSweepCts = cts;
        _ = Task.Run(() => PresenceSweepLoopAsync(cts.Token));
    }

    private void StopPresenceSweepAndClear()
    {
        try { _presenceSweepCts?.Cancel(); } catch { }
        try { _presenceSweepCts?.Dispose(); } catch { }
        _presenceSweepCts = null;

        ClearOnlineNodes();
    }

    private void ClearOnlineNodes()
    {
        if (!_onlineNodes.IsEmpty)
        {
            _onlineNodes.Clear();
            OnlineNodesChanged?.Invoke(Array.Empty<ActiveNodeState>());
        }
    }

    private async Task PresenceSweepLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(ItdlConstants.PresenceSweepIntervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                SweepExpiredNodes();
                EvaluateCotHeartbeatWatchdog();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SweepExpiredNodes()
    {
        if (_onlineNodes.IsEmpty)
            return;

        int timeoutSec = Math.Clamp(
            _options.PresenceTimeoutSeconds,
            ItdlConstants.MinPresenceTimeoutSeconds,
            ItdlConstants.MaxPresenceTimeoutSeconds);

        DateTime nowUtc = DateTime.UtcNow;
        List<string>? expiredNames = null;

        foreach (KeyValuePair<string, ActiveNodeState> kv in _onlineNodes)
        {
            if ((nowUtc - kv.Value.LastSeenUtc).TotalSeconds < timeoutSec)
                continue;

            if (_onlineNodes.TryRemove(kv))
            {
                expiredNames ??= [];
                expiredNames.Add(kv.Value.NameCpa);
            }
        }

        if (expiredNames is { Count: > 0 })
        {
            _logService.Log("RED", $"Nodo OFFLINE por timeout ({timeoutSec} s): {string.Join(", ", expiredNames)}");
            OnlineNodesChanged?.Invoke(GetOnlineNodesSnapshot());
        }
    }

    private void EvaluateCotHeartbeatWatchdog()
    {
        if (ActiveLinkMode != ItdlLinkMode.Wan || !_wanTransport.IsRunning || string.IsNullOrEmpty(ActiveCotIpWan))
            return;

        DateTime referenceUtc = _lastActiveCotHeartbeatUtc != DateTime.MinValue
            ? _lastActiveCotHeartbeatUtc
            : _wanConnectedSinceUtc;

        if (referenceUtc == DateTime.MinValue)
            return;

        double elapsedSec = (DateTime.UtcNow - referenceUtc).TotalSeconds;
        if (elapsedSec > ItdlConstants.WanCotLossAlertSeconds && !Volatile.Read(ref _isCotHeartbeatLost))
        {
            Volatile.Write(ref _isCotHeartbeatLost, true);
            string cotName = ActiveCotName ?? "COT";
            string cotIp = ActiveCotIpWan;
            string alertMsg = $"⚠ SIN LATIDO DE {cotName} ({cotIp}) > {ItdlConstants.WanCotLossAlertSeconds} s — Cambio manual si hay orden.";
            _logService.Log("WAN-ALERT", alertMsg);
            CotHeartbeatAlertChanged?.Invoke(true, alertMsg);
        }
    }

    private void ClearCotAlertIfRecovered()
    {
        if (!Volatile.Read(ref _isCotHeartbeatLost))
            return;

        Volatile.Write(ref _isCotHeartbeatLost, false);
        _logService.Log("WAN", $"Latido recuperado del COT {ActiveCotName ?? "COT"} ({ActiveCotIpWan ?? "--"}).");
        CotHeartbeatAlertChanged?.Invoke(false, null);
    }

    private void ClearCotAlertLocked()
    {
        if (!Volatile.Read(ref _isCotHeartbeatLost))
            return;

        Volatile.Write(ref _isCotHeartbeatLost, false);
        CotHeartbeatAlertChanged?.Invoke(false, null);
    }

    public void Dispose()
    {
        _rfTransport.DatagramReceived -= OnRfDatagramReceived;
        _wanTransport.DatagramReceived -= OnWanDatagramReceived;
        _wifiMonitor.WifiReady -= OnWifiReady;
        _wifiMonitor.WifiLost -= OnWifiLost;
        _wanMonitor.WanStateChanged -= OnWanStateChanged;
        _networkSettings.SettingsChanged -= OnNetworkSettingsChanged;
        Stop();
        _wifiMonitor.Dispose();
        _wanMonitor.Dispose();
        _wanTransport.Dispose();
        _lifecycleLock.Dispose();
    }
}
