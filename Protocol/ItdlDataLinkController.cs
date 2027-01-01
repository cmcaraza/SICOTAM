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
    private static readonly TimeSpan BridgeLogInterval = TimeSpan.FromSeconds(15);

    private sealed record RfGatewayPeer(
        string IdTacticoHex,
        string NameCpa,
        string LastIp,
        DateTime LastSeenUtc);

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
    private readonly object _dualGwSync = new();

    // Caché anti-bucle en RAM de IVs AES-256-GCM (12 B, TTL 10 s monotónico)
    private readonly IvDeduplicationCache _ivCache = new();

    // Tabla en RAM de nodos activos indexada por id_tactico (hex 32 B)
    private readonly ConcurrentDictionary<string, ActiveNodeState> _onlineNodes =
        new(StringComparer.OrdinalIgnoreCase);

    // Tabla en RAM de pasarelas remotas escuchadas directamente en la malla RF (:5005)
    private readonly ConcurrentDictionary<string, RfGatewayPeer> _rfGatewayPeers =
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

    private bool _isDualGatewayDetected;
    private string? _dualGatewayAlertMessage;
    private string _lastDualGatewaySignature = string.Empty;

    private int _rxHeartbeatCounter;
    private DateTime _lastHbLogUtc = DateTime.MinValue;
    private int _rxTrackCounter;
    private DateTime _lastTrackLogUtc = DateTime.MinValue;
    private int _bridgedRfToWanCounter;
    private int _bridgedWanToRfCounter;
    private DateTime _lastBridgeLogUtc = DateTime.MinValue;

    public event Action<string>? StatusChanged;
    public event Action<string, string, byte[]>? HeartbeatReceived;
    public event Action<IReadOnlyList<ActiveNodeState>>? OnlineNodesChanged;
    public event Action<string, string, TacticalChat>? ChatReceived;
    public event Action<string, TacticalChat>? ChatSent;
    public event Action<TacticalTrack, string>? TrackReceived;
    public event Action<PointOfInterest, string>? PoiReceived;
    public event Action<AreaOfInterest, string>? AoiReceived;
    public event Action<bool, string?>? CotHeartbeatAlertChanged;
    public event Action<bool, string?>? DualGatewayAlertChanged;

    public ItdlLinkMode ActiveLinkMode { get; private set; } = ItdlLinkMode.Rf;
    public int ActiveWanHubIndex { get; private set; } = 1;
    public string? ActiveCotName { get; private set; }
    public string? ActiveCotIpWan { get; private set; }
    public bool IsCotHeartbeatLost => Volatile.Read(ref _isCotHeartbeatLost);

    public bool IsRfRunning => _rfTransport.IsRunning;
    public bool IsWanRunning => _wanTransport.IsRunning;
    public bool IsGatewayActive =>
        ActiveLinkMode == ItdlLinkMode.RfWan && _rfTransport.IsRunning && _wanTransport.IsRunning;

    public bool IsDualGatewayDetected => Volatile.Read(ref _isDualGatewayDetected);
    public string? DualGatewayAlertMessage => Volatile.Read(ref _dualGatewayAlertMessage);

    public bool IsRunning => ActiveLinkMode switch
    {
        ItdlLinkMode.Wan => _wanTransport.IsRunning,
        ItdlLinkMode.RfWan => _rfTransport.IsRunning || _wanTransport.IsRunning,
        _ => _rfTransport.IsRunning
    };

    public bool IsBftTransmitting => Volatile.Read(ref _isBftTransmitting);
    public string? LocalIpHost { get; private set; }
    public string? LocalIpWan { get; private set; }

    public string? LocalActiveIp => ActiveLinkMode switch
    {
        ItdlLinkMode.Wan => LocalIpWan,
        ItdlLinkMode.RfWan => FormatHybridLocalIp(LocalIpHost, LocalIpWan),
        _ => LocalIpHost
    };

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
            _ivCache.Clear();
            StartPresenceSweepIfNeeded();

            if (ActiveLinkMode == ItdlLinkMode.Wan)
            {
                _wifiMonitor.StopMonitoring();
                _backgroundService.Start("Enlace ITDL WAN iniciando. Esperando túnel Tailscale...");
                _wanMonitor.StartMonitoring();
                return await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
            }

            if (ActiveLinkMode == ItdlLinkMode.RfWan)
            {
                _backgroundService.Start("Pasarela ITDL RF + WAN iniciando (Wi-Fi :5005 + Tailscale :5006)...");
                _wifiMonitor.StartMonitoring();
                _wanMonitor.StartMonitoring();

                bool rfOk = await EnsureRfConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
                bool wanOk = await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
                UpdateBackgroundNotificationLocked();
                EvaluateDualGatewayState();
                return rfOk || wanOk;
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
            bool alreadyReady = mode == ItdlLinkMode.RfWan ? IsGatewayActive : IsRunning;
            if (ActiveLinkMode == mode && (!_autoReconnectEnabled || alreadyReady))
                return IsRunning;

            // Reinicio atómico: cerrar transportes previos, limpiar presencia, caché IV y alertas
            StopAllTransportsLocked();
            _ivCache.Clear();
            ClearOnlineNodes();
            ClearDualGatewayState();
            ClearCotAlertLocked();

            if (!UsesRf(mode))
                _wifiMonitor.StopMonitoring();
            if (!UsesWan(mode))
                _wanMonitor.StopMonitoring();

            ActiveLinkMode = mode;
            _options.ActiveLinkMode = mode;

            string modeSwitchLog = mode switch
            {
                ItdlLinkMode.Wan => "Cambio atómico a modo SOLO WAN (:5006 Tailscale).",
                ItdlLinkMode.RfWan => "Cambio atómico a modo PASARELA RF + WAN (:5005 Harris ANW2C + :5006 Tailscale).",
                _ => "Cambio atómico a modo SOLO RF (:5005 Harris ANW2C)."
            };
            _logService.Log("ENLACE", modeSwitchLog);

            if (!_autoReconnectEnabled)
            {
                StatusChanged?.Invoke(mode switch
                {
                    ItdlLinkMode.Wan => "Modo SOLO WAN seleccionado.",
                    ItdlLinkMode.RfWan => "Modo PASARELA RF + WAN seleccionado.",
                    _ => "Modo SOLO RF seleccionado."
                });
                return false;
            }

            if (mode == ItdlLinkMode.Wan)
            {
                _wanMonitor.StartMonitoring();
                return await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
            }

            if (mode == ItdlLinkMode.RfWan)
            {
                _wifiMonitor.StartMonitoring();
                _wanMonitor.StartMonitoring();

                bool rfOk = await EnsureRfConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
                bool wanOk = await EnsureWanConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
                UpdateBackgroundNotificationLocked();
                EvaluateDualGatewayState();
                return rfOk || wanOk;
            }

            _wifiMonitor.StartMonitoring();
            bool started = await EnsureRfConnectedLockedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
            EvaluateDualGatewayState();
            return started;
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

            if (!UsesWan(ActiveLinkMode) || !_autoReconnectEnabled)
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
                UpdateBackgroundNotificationLocked();
                string redirectMsg = $"ITDL WAN redirigido en caliente -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort})";
                _logService.Log("WAN", redirectMsg);
                StatusChanged?.Invoke(redirectMsg);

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
            StopAllTransportsLocked();
            _ivCache.Clear();
            ClearDualGatewayState();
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

                    bool needsRfRestart = UsesRf(ActiveLinkMode) && _rfTransport.IsRunning &&
                        (!string.Equals(_activeMulticastAddress, _options.MulticastAddress, StringComparison.OrdinalIgnoreCase) ||
                         _activeRfPort != _options.Port ||
                         _activeMulticastTtl != _options.MulticastTtl);

                    bool needsWanRestart = UsesWan(ActiveLinkMode) && _wanTransport.IsRunning &&
                        _activeWanPort != _options.WanPort;

                    bool needsHeartbeatRestart = _activeHeartbeatIntervalMs != _options.HeartbeatIntervalMs;

                    if (!needsRfRestart && !needsWanRestart && needsHeartbeatRestart)
                    {
                        RestartHeartbeatLoopLocked(CancellationToken.None);
                        _logService.Log(
                            "RED",
                            $"Heartbeat ITDL actualizado en caliente: {_options.HeartbeatIntervalMs} ms | Timeout presencia: {_options.PresenceTimeoutSeconds} s");
                        return;
                    }

                    if (needsRfRestart)
                    {
                        bool rfRestarted = await EnsureRfConnectedLockedAsync(forceRestart: true, CancellationToken.None).ConfigureAwait(false);
                        if (rfRestarted)
                        {
                            _logService.Log(
                                "RED",
                                $"Red ITDL RF reconfigurada en caliente -> {_options.MulticastAddress}:{_options.Port} (TTL {_options.MulticastTtl}, HB {_options.HeartbeatIntervalMs} ms, Timeout {_options.PresenceTimeoutSeconds} s)");
                        }
                    }

                    if (needsWanRestart)
                    {
                        bool wanRestarted = await EnsureWanConnectedLockedAsync(forceRestart: true, CancellationToken.None).ConfigureAwait(false);
                        if (wanRestarted)
                        {
                            _logService.Log(
                                "WAN",
                                $"Red ITDL WAN reconfigurada en caliente -> {ActiveCotIpWan}:{_options.WanPort} (HB {_options.HeartbeatIntervalMs} ms, Timeout {_options.PresenceTimeoutSeconds} s)");
                        }
                    }

                    if (needsHeartbeatRestart && IsRunning && _activeHeartbeatIntervalMs != _options.HeartbeatIntervalMs)
                    {
                        RestartHeartbeatLoopLocked(CancellationToken.None);
                    }

                    UpdateBackgroundNotificationLocked();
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
        if (!_autoReconnectEnabled || !UsesRf(ActiveLinkMode))
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_autoReconnectEnabled && UsesRf(ActiveLinkMode))
                {
                    await EnsureRfConnectedLockedAsync(forceRestart, CancellationToken.None).ConfigureAwait(false);
                    UpdateBackgroundNotificationLocked();
                    EvaluateDualGatewayState();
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
        if (!_autoReconnectEnabled || !UsesRf(ActiveLinkMode))
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!UsesRf(ActiveLinkMode))
                    return;

                if (_rfTransport.IsRunning || !string.IsNullOrEmpty(LocalIpHost))
                {
                    StopRfTransportOnlyLocked();
                    UpdateBackgroundNotificationLocked();

                    string lostMsg = ActiveLinkMode == ItdlLinkMode.RfWan && _wanTransport.IsRunning
                        ? "Wi-Fi táctico perdido. Pasarela degradada a SOLO WAN (bit GATEWAY apagado) en espera de RF..."
                        : "Wi-Fi desconectado. Enlace ITDL RF pausado en espera de reconexión...";

                    _logService.Log(ActiveLinkMode == ItdlLinkMode.RfWan ? "GW" : "RED", lostMsg);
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
        if (!_autoReconnectEnabled || !UsesWan(ActiveLinkMode))
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_autoReconnectEnabled || !UsesWan(ActiveLinkMode))
                    return;

                if (wanIp is null)
                {
                    if (_wanTransport.IsRunning || !string.IsNullOrEmpty(LocalIpWan))
                    {
                        StopWanTransportOnlyLocked();
                        UpdateBackgroundNotificationLocked();

                        string lostMsg = ActiveLinkMode == ItdlLinkMode.RfWan && _rfTransport.IsRunning
                            ? "Túnel Tailscale caído. Pasarela degradada a SOLO RF (bit GATEWAY apagado) en espera de VPN..."
                            : "Túnel Tailscale caído. Enlace ITDL WAN en espera...";

                        _logService.Log(ActiveLinkMode == ItdlLinkMode.RfWan ? "GW" : "WAN", lostMsg);
                        StatusChanged?.Invoke(lostMsg);
                    }
                    return;
                }

                await EnsureWanConnectedLockedAsync(forceRestart: false, CancellationToken.None).ConfigureAwait(false);
                UpdateBackgroundNotificationLocked();
                EvaluateDualGatewayState();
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
        if (!_autoReconnectEnabled || !UsesRf(ActiveLinkMode))
            return false;

        if (!_wifiMonitor.IsWifiBound)
        {
            if (_rfTransport.IsRunning)
                StopRfTransportOnlyLocked();

            UpdateBackgroundNotificationLocked();
            if (ActiveLinkMode == ItdlLinkMode.RfWan)
            {
                const string waitGwRfMsg = "RF+WAN: esperando red Wi-Fi táctica para abrir Socket A (:5005)...";
                _logService.Log("RED", waitGwRfMsg);
                StatusChanged?.Invoke(waitGwRfMsg);
            }
            return false;
        }

        var localIps = _rfTransport.GetAvailableIpv4Addresses();
        if (localIps.Count == 0)
        {
            if (_rfTransport.IsRunning)
                StopRfTransportOnlyLocked();

            UpdateBackgroundNotificationLocked();
            const string noIpMsg = "Sin dirección IPv4 activa en Wi-Fi. Esperando asignación...";
            _logService.Log("RED", noIpMsg);
            StatusChanged?.Invoke(noIpMsg);
            return false;
        }

        IPAddress? matchedIp = null;
        TacticalNode? matchedNode = null;
        foreach (var ip in localIps)
        {
            // Mapa 1 exclusivo RF (ip_host)
            TacticalNode? candidate = _registry.GetNodeByIpHost(ip.ToString());
            if (candidate?.MissionKey is { Length: ItdlConstants.KeySizeBytes })
            {
                matchedIp = ip;
                matchedNode = candidate;
                break;
            }
        }

        if (matchedIp is null || matchedNode is null)
        {
            if (_rfTransport.IsRunning)
                StopRfTransportOnlyLocked();

            string detected = string.Join(", ", localIps.Select(ip => ip.ToString()));
            UpdateBackgroundNotificationLocked();
            string unauthMsg = $"IP local RF ({detected}) no está en el Plan de Comunicaciones.";
            _logService.Log("RED-ERR", unauthMsg);
            StatusChanged?.Invoke(unauthMsg);
            return false;
        }

        string matchedIpStr = matchedIp.ToString();

        // Fail-closed: en RF+WAN validar coherencia de identidad entre Mapa 1 (RF) y Mapa 2 (WAN)
        if (_wanTransport.IsRunning &&
            LocalIdTactico is { Length: > 0 } existingWanId &&
            matchedNode.IdTactico is { Length: > 0 } candidateRfId &&
            !candidateRfId.AsSpan().SequenceEqual(existingWanId))
        {
            if (_rfTransport.IsRunning)
                StopRfTransportOnlyLocked();

            string conflictMsg =
                $"Conflicto de identidad RF/WAN: IP RF {matchedIpStr} ({matchedNode.NameCpa}) no coincide con IP WAN {LocalIpWan} ({LocalNameCpa}). Puenteo bloqueado.";
            _logService.Log("GW-ERR", conflictMsg);
            StatusChanged?.Invoke(conflictMsg);
            return false;
        }

        if (!forceRestart && _rfTransport.IsRunning &&
            string.Equals(LocalIpHost, matchedIpStr, StringComparison.OrdinalIgnoreCase) &&
            _activeRfPort == _options.Port &&
            string.Equals(_activeMulticastAddress, _options.MulticastAddress, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        StopRfTransportOnlyLocked();

        bool started = await _rfTransport.StartAsync(matchedIp, cancellationToken).ConfigureAwait(false);
        if (!started)
            return false;

        LocalIpHost = matchedIpStr;
        LocalIdTactico = matchedNode.IdTactico is { Length: > 0 } ? matchedNode.IdTactico.ToArray() : null;
        LocalNameCpa = string.IsNullOrWhiteSpace(matchedNode.NameCpa) ? "LOCAL" : matchedNode.NameCpa;

        _activeMulticastAddress = _options.MulticastAddress;
        _activeRfPort = _options.Port;
        _activeMulticastTtl = _options.MulticastTtl;

        EnsureHeartbeatLoopRunningLocked(cancellationToken);
        UpdateBackgroundNotificationLocked();
        EvaluateDualGatewayState();

        if (ActiveLinkMode == ItdlLinkMode.RfWan && !IsNominalGatewayMode(matchedNode.ModoComns))
        {
            _logService.Log("GW", $"Relevo en campo: {LocalNameCpa} habilitado en RF+WAN (modo_comns nominal CSV: {matchedNode.ModoComns}).");
        }

        string activeMsg =
            $"ITDL RF ACTIVO ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port} | HB {_options.HeartbeatIntervalMs} ms | TO {_options.PresenceTimeoutSeconds} s";
        _logService.Log("RED", activeMsg);

        if (IsGatewayActive)
        {
            string gwMsg =
                $"PASARELA RF+WAN ACTIVA: RF ({LocalIpHost}:{_activeRfPort}) <-> WAN ({LocalIpWan}:{_activeWanPort} -> {ActiveCotName}) [Split Horizon + Caché IV 12B/10s]";
            _logService.Log("GW", gwMsg);
            StatusChanged?.Invoke(gwMsg);
        }
        else
        {
            StatusChanged?.Invoke(activeMsg);
        }

        return true;
    }

    private async Task<bool> EnsureWanConnectedLockedAsync(bool forceRestart, CancellationToken cancellationToken)
    {
        if (!_autoReconnectEnabled || !UsesWan(ActiveLinkMode))
            return false;

        IPAddress? localWanIp = _wanMonitor.LocalWanIp;
        if (!_wanMonitor.IsVpnActive || localWanIp is null)
        {
            if (_wanTransport.IsRunning)
                StopWanTransportOnlyLocked();

            ClearCotAlertLocked();
            UpdateBackgroundNotificationLocked();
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
            if (_wanTransport.IsRunning)
                StopWanTransportOnlyLocked();

            ClearCotAlertLocked();
            UpdateBackgroundNotificationLocked();
            string unauthMsg = $"IP Tailscale local ({localWanIpStr}) no autorizada en columna ip_wan del Plan CSV.";
            _logService.Log("WAN-ERR", unauthMsg);
            StatusChanged?.Invoke(unauthMsg);
            return false;
        }

        // Fail-closed: en RF+WAN validar coherencia de identidad entre Mapa 1 (RF) y Mapa 2 (WAN)
        if (_rfTransport.IsRunning &&
            LocalIdTactico is { Length: > 0 } existingRfId &&
            localNode.IdTactico is { Length: > 0 } candidateWanId &&
            !candidateWanId.AsSpan().SequenceEqual(existingRfId))
        {
            if (_wanTransport.IsRunning)
                StopWanTransportOnlyLocked();

            ClearCotAlertLocked();
            string conflictMsg =
                $"Conflicto de identidad RF/WAN: IP WAN {localWanIpStr} ({localNode.NameCpa}) no coincide con IP RF {LocalIpHost} ({LocalNameCpa}). Puenteo bloqueado.";
            _logService.Log("GW-ERR", conflictMsg);
            StatusChanged?.Invoke(conflictMsg);
            return false;
        }

        TacticalNode? cotNode = _registry.GetWanHubNode(ActiveWanHubIndex);
        if (cotNode is null || string.IsNullOrWhiteSpace(cotNode.IpWan) ||
            !IPAddress.TryParse(cotNode.IpWan, out IPAddress? cotIp))
        {
            if (_wanTransport.IsRunning)
                StopWanTransportOnlyLocked();

            ClearCotAlertLocked();
            UpdateBackgroundNotificationLocked();
            string cotLabel = ActiveWanHubIndex == 2 ? "WAN_HUB_2" : "WAN_HUB_1";
            string noCotMsg = $"No hay {cotLabel} válido en el Plan CSV para enlace WAN.";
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

        StopWanTransportOnlyLocked();

        bool started = await _wanTransport.StartAsync(localWanIp, cotIp, wanPort, cancellationToken).ConfigureAwait(false);
        if (!started)
            return false;

        LocalIpWan = localWanIpStr;
        LocalIdTactico = localNode.IdTactico is { Length: > 0 } ? localNode.IdTactico.ToArray() : null;
        LocalNameCpa = string.IsNullOrWhiteSpace(localNode.NameCpa) ? "LOCAL" : localNode.NameCpa;
        ActiveCotName = cotNode.NameCpa;
        ActiveCotIpWan = cotNode.IpWan;
        _activeCotIdHex = cotNode.IdTactico is { Length: > 0 }
            ? Convert.ToHexString(cotNode.IdTactico)
            : null;

        _activeWanPort = wanPort;
        _wanConnectedSinceUtc = DateTime.UtcNow;
        _lastActiveCotHeartbeatUtc = DateTime.MinValue;
        ClearCotAlertLocked();

        EnsureHeartbeatLoopRunningLocked(cancellationToken);
        UpdateBackgroundNotificationLocked();
        EvaluateDualGatewayState();

        if (ActiveLinkMode == ItdlLinkMode.RfWan && !_rfTransport.IsRunning && !IsNominalGatewayMode(localNode.ModoComns))
        {
            _logService.Log("GW", $"Relevo en campo: {LocalNameCpa} habilitado en RF+WAN (modo_comns nominal CSV: {localNode.ModoComns}).");
        }

        string cotTag = ActiveWanHubIndex == 2 ? "COT SEC" : "COT PRIN";
        string activeMsg =
            $"ITDL WAN ACTIVO ({LocalIpWan} / {_wanMonitor.InterfaceName ?? "tun0"}) -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{wanPort}) | HB {_options.HeartbeatIntervalMs} ms";
        _logService.Log("WAN", activeMsg);

        if (IsGatewayActive)
        {
            string gwMsg =
                $"PASARELA RF+WAN ACTIVA: RF ({LocalIpHost}:{_activeRfPort}) <-> WAN ({LocalIpWan}:{wanPort} -> {ActiveCotName}) [Split Horizon + Caché IV 12B/10s]";
            _logService.Log("GW", gwMsg);
            StatusChanged?.Invoke(gwMsg);
        }
        else
        {
            StatusChanged?.Invoke(activeMsg);
        }

        return true;
    }

    private void EnsureHeartbeatLoopRunningLocked(CancellationToken cancellationToken)
    {
        if (_heartbeatCts is not null &&
            !_heartbeatCts.IsCancellationRequested &&
            _activeHeartbeatIntervalMs == _options.HeartbeatIntervalMs)
        {
            // Ya corre con el intervalo actual: emitir un latido inmediato para reflejar cambio de NodeStatusFlag
            _ = Task.Run(() => TrySendHeartbeatSafeAsync(CancellationToken.None));
            return;
        }

        RestartHeartbeatLoopLocked(cancellationToken);
    }

    private void RestartHeartbeatLoopLocked(CancellationToken cancellationToken)
    {
        StopHeartbeatLoopLocked();

        _activeHeartbeatIntervalMs = _options.HeartbeatIntervalMs;
        _heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken hbToken = _heartbeatCts.Token;
        _ = Task.Run(() => HeartbeatLoopAsync(hbToken));
    }

    private void StopHeartbeatLoopLocked()
    {
        try { _heartbeatCts?.Cancel(); } catch { }
        try { _heartbeatCts?.Dispose(); } catch { }
        _heartbeatCts = null;
        _activeHeartbeatIntervalMs = 0;
    }

    private void StopRfTransportOnlyLocked()
    {
        _rfTransport.Stop();
        _rfGatewayPeers.Clear();

        LocalIpHost = null;
        _activeMulticastAddress = string.Empty;
        _activeRfPort = 0;
        _activeMulticastTtl = 0;

        if (!_wanTransport.IsRunning)
        {
            StopHeartbeatLoopLocked();
            LocalNameCpa = null;
            LocalIdTactico = null;
        }
        else
        {
            // Caída parcial en RF+WAN: WAN sigue operativo; emitir latido sin RF ni GATEWAY
            _ = Task.Run(() => TrySendHeartbeatSafeAsync(CancellationToken.None));
        }

        EvaluateDualGatewayState();
    }

    private void StopWanTransportOnlyLocked()
    {
        _wanTransport.Stop();

        LocalIpWan = null;
        ActiveCotName = null;
        ActiveCotIpWan = null;
        _activeCotIdHex = null;
        _wanConnectedSinceUtc = DateTime.MinValue;
        _lastActiveCotHeartbeatUtc = DateTime.MinValue;
        _activeWanPort = 0;
        ClearCotAlertLocked();

        if (!_rfTransport.IsRunning)
        {
            StopHeartbeatLoopLocked();
            LocalNameCpa = null;
            LocalIdTactico = null;
        }
        else
        {
            // Caída parcial en RF+WAN: RF sigue operativo; emitir latido sin WAN ni GATEWAY
            _ = Task.Run(() => TrySendHeartbeatSafeAsync(CancellationToken.None));
        }

        EvaluateDualGatewayState();
    }

    private void StopAllTransportsLocked()
    {
        StopHeartbeatLoopLocked();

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
    }

    private void UpdateBackgroundNotificationLocked()
    {
        if (!_autoReconnectEnabled)
            return;

        if (ActiveLinkMode == ItdlLinkMode.RfWan)
        {
            if (IsGatewayActive)
            {
                string cotTag = ActiveWanHubIndex == 2 ? "COT SEC" : "COT PRIN";
                _backgroundService.UpdateStatus(
                    $"PASARELA RF+WAN: {LocalNameCpa} ({LocalIpHost} | {LocalIpWan}) <-> {cotTag} {ActiveCotName}");
            }
            else if (_rfTransport.IsRunning)
            {
                _backgroundService.UpdateStatus(
                    $"RF+WAN DEGRADADA (SOLO RF): {LocalNameCpa} ({LocalIpHost}) · Esperando Tailscale...");
            }
            else if (_wanTransport.IsRunning)
            {
                _backgroundService.UpdateStatus(
                    $"RF+WAN DEGRADADA (SOLO WAN): {LocalNameCpa} ({LocalIpWan}) · Esperando Wi-Fi RF...");
            }
            else
            {
                _backgroundService.UpdateStatus("Pasarela RF+WAN en espera de Wi-Fi táctico y Tailscale...");
            }

            return;
        }

        if (ActiveLinkMode == ItdlLinkMode.Wan)
        {
            if (_wanTransport.IsRunning)
            {
                string cotTag = ActiveWanHubIndex == 2 ? "COT SEC" : "COT PRIN";
                _backgroundService.UpdateStatus(
                    $"ITDL WAN ACTIVO: {LocalNameCpa} ({LocalIpWan}) -> {cotTag} {ActiveCotName} ({ActiveCotIpWan}:{_activeWanPort})");
            }
            else
            {
                _backgroundService.UpdateStatus("Esperando túnel Tailscale (100.x.y.z)...");
            }

            return;
        }

        if (_rfTransport.IsRunning)
        {
            _backgroundService.UpdateStatus(
                $"ITDL RF ACTIVO: {LocalNameCpa} ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port}");
        }
        else
        {
            _backgroundService.UpdateStatus("Esperando enlace con red Wi-Fi táctica...");
        }
    }

    private int BuildLocalStatusCode()
    {
        int flags = (int)NodeStatusFlag.NodeStatusOnline;

        bool rfUp = _rfTransport.IsRunning;
        bool wanUp = _wanTransport.IsRunning;

        if (rfUp)
        {
            flags |= (int)NodeStatusFlag.NodeStatusRf;
        }

        if (wanUp)
        {
            flags |= (int)NodeStatusFlag.NodeStatusWan;
        }

        // Candado #5: NODE_STATUS_GATEWAY solo cuando RfWan tiene ambos transportes operativos
        if (ActiveLinkMode == ItdlLinkMode.RfWan && rfUp && wanUp)
        {
            flags |= (int)NodeStatusFlag.NodeStatusGateway;
        }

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

        if (UsesRf(ActiveLinkMode) && _rfTransport.IsRunning)
        {
            string? rfIp = LocalIpHost;
            if (!string.IsNullOrEmpty(rfIp))
            {
                byte[]? rfMk = _registry.GetMissionKeyForIp(rfIp);
                byte[]? rfId = _registry.GetIdTacticoForIp(rfIp);
                if (rfMk is not null && rfId is not null)
                {
                    missionKey = rfMk;
                    idTactico = rfId;
                    return true;
                }
            }
        }

        if (UsesWan(ActiveLinkMode) && _wanTransport.IsRunning)
        {
            string? wanIp = LocalIpWan;
            if (!string.IsNullOrEmpty(wanIp))
            {
                byte[]? wanMk = _registry.GetMissionKeyForWanIp(wanIp);
                byte[]? wanId = _registry.GetIdTacticoForWanIp(wanIp);
                if (wanMk is not null && wanId is not null)
                {
                    missionKey = wanMk;
                    idTactico = wanId;
                    return true;
                }
            }
        }

        return false;
    }

    private async Task<bool> SendFrameViaActiveTransportAsync(byte[] frame, CancellationToken cancellationToken)
    {
        if (frame.Length == 0)
            return false;

        // Pre-registrar el IV de 12 B de nuestra propia trama para descartar cualquier eco/bucle al instante
        _ivCache.TryRegisterFromFrame(frame);

        if (ActiveLinkMode == ItdlLinkMode.Wan)
        {
            return await _wanTransport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        if (ActiveLinkMode == ItdlLinkMode.RfWan)
        {
            bool rfSent = false;
            bool wanSent = false;

            if (_rfTransport.IsRunning)
            {
                rfSent = await _rfTransport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
            }

            if (_wanTransport.IsRunning)
            {
                wanSent = await _wanTransport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
            }

            return rfSent || wanSent;
        }

        return await _rfTransport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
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
        if (!UsesRf(ActiveLinkMode))
            return;

        ProcessIncomingDatagram(rawData, senderIp, isWan: false);
    }

    private void OnWanDatagramReceived(byte[] rawData, string senderIp)
    {
        if (!UsesWan(ActiveLinkMode))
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

        // 1. Aislamiento estricto de dominios (Regla #4): RF -> Mapa 1 (ip_host), WAN -> Mapa 2 (ip_wan)
        byte[]? missionKey = isWan
            ? _registry.GetMissionKeyForWanIp(senderIp)
            : _registry.GetMissionKeyForIp(senderIp);

        if (missionKey is null)
        {
            string domain = isWan ? "WAN" : "RF";
            _logService.Log("RX-ERR", $"ITDL({domain}) trama bloqueada (IP {senderIp} fuera de Plan)");
            return;
        }

        // 2. Autenticación criptográfica AES-256-GCM + AAD obligatorio ANTES de tocar caché IV o puentear
        ItdlParseResult parsed = _frameParser.Parse(rawData, missionKey);
        if (!parsed.Success)
        {
            _logService.Log("RX-ERR", "ITDL trama rechazada (TAG/AAD inválido)");
            return;
        }

        // 3. Caché anti-bucle IV 12 B (TTL 10 s monotónico)
        if (!_ivCache.TryRegisterFromFrame(rawData))
        {
            return;
        }

        bool shouldBridge = false;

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

                        // Candado #3: Heartbeat siempre exige autorización en Mapa 3
                        if (knownNode is null)
                        {
                            _logService.Log("RX-ERR", $"ITDL(HB) rechazado: id_tactico fuera de Plan CSV (IP {senderIp}).");
                            break;
                        }

                        string nameCpa = knownNode.NameCpa;
                        string role = knownNode.Role;
                        int statusCode = hb.StatusCode != 0
                            ? hb.StatusCode
                            : (int)NodeStatusFlag.NodeStatusOnline;

                        // En WAN Fan-Out el UDP viene del COT Hub; conservar la IP WAN real del nodo si existe en Plan
                        string displayIp = isWan && !string.IsNullOrWhiteSpace(knownNode.IpWan)
                            ? knownNode.IpWan
                            : senderIp;

                        if (isWan && !string.IsNullOrEmpty(_activeCotIdHex) &&
                            string.Equals(idHex, _activeCotIdHex, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastActiveCotHeartbeatUtc = DateTime.UtcNow;
                            ClearCotAlertIfRecovered();
                        }

                        // Candado #2: rastrear pasarelas activas únicamente en nuestra malla RF (:5005)
                        if (!isWan)
                        {
                            TrackRfGatewayPeer(idHex, nameCpa, senderIp, statusCode);
                        }

                        RegisterActiveNodeHeartbeat(idHex, nameCpa, role, displayIp, statusCode);
                        RecordHeartbeatLog();
                        HeartbeatReceived?.Invoke(nameCpa, displayIp, idBytes);
                        shouldBridge = true;
                        break;
                    }

                case ItdlMessageType.Chat:
                    {
                        var chat = TacticalChat.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        byte[] idBytes = chat.IdTactico.ToByteArray();
                        if (idBytes.Length == 0 || IsSelfTacticalId(idBytes))
                            break;

                        // Candado #3: Chat siempre exige autorización en Mapa 3
                        TacticalNode? knownNode = _registry.GetNodeByIdTactico(idBytes);
                        if (knownNode is null)
                        {
                            _logService.Log("RX-ERR", $"ITDL(MSJ) rechazado: id_tactico fuera de Plan CSV (IP {senderIp}).");
                            break;
                        }

                        _logService.Log("RX", $"ITDL(MSJ) recibido ({rawData.Length} B)");
                        ChatReceived?.Invoke(knownNode.NameCpa, senderIp, chat);
                        shouldBridge = true;
                        break;
                    }

                case ItdlMessageType.Track:
                    {
                        var track = TacticalTrack.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (track.IdTactico.IsEmpty || IsSelfTacticalId(track.IdTactico.Span))
                            break;

                        if (!ValidateRemitenteIfPresent(track.IdTacticoRemitente.Span, "TRK", senderIp))
                            break;

                        RecordTrackLog(rawData.Length);
                        TrackReceived?.Invoke(track, senderIp);
                        shouldBridge = true;
                        break;
                    }

                case ItdlMessageType.Poi:
                    {
                        var poi = PointOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (poi.IdTactico.IsEmpty)
                            break;

                        if (!ValidateRemitenteIfPresent(poi.IdTacticoRemitente.Span, "POI", senderIp))
                            break;

                        _logService.Log("RX", $"ITDL(POI) recibido ({rawData.Length} B)");
                        PoiReceived?.Invoke(poi, senderIp);
                        shouldBridge = true;
                        break;
                    }

                case ItdlMessageType.Aoi:
                    {
                        var aoi = AreaOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (aoi.IdTactico.IsEmpty)
                            break;

                        if (!ValidateRemitenteIfPresent(aoi.IdTacticoRemitente.Span, "AOI", senderIp))
                            break;

                        _logService.Log("RX", $"ITDL(AOI) recibido ({rawData.Length} B)");
                        AoiReceived?.Invoke(aoi, senderIp);
                        shouldBridge = true;
                        break;
                    }
            }
        }
        catch (Exception ex)
        {
            _logService.Log("RX-ERR", $"Error Protobuf ({parsed.MessageType}): {ex.Message}");
            return;
        }

        // 4. Puenteo RF <-> WAN con Split Horizon estricto y reenvío raw byte-a-byte (mismo IV 12 B)
        if (shouldBridge && IsGatewayActive)
        {
            bool bridgeToWan = !isWan; // RF -> WAN únicamente; WAN -> RF únicamente
            _ = BridgeRawFrameSafeAsync(rawData, bridgeToWan);
        }
    }

    private bool ValidateRemitenteIfPresent(ReadOnlySpan<byte> remitenteId, string shortTag, string senderIp)
    {
        // Candado #3: si viene vacío (legacy v1.0.0) se permite porque ya superó Mapa 1/2 + AES-256-GCM/AAD
        if (remitenteId.IsEmpty)
            return true;

        // Anti-eco estricto en ambos dominios
        if (IsSelfTacticalId(remitenteId))
            return false;

        // Si viene poblado, debe existir en Mapa 3
        if (_registry.GetNodeByIdTactico(remitenteId) is null)
        {
            _logService.Log("RX-ERR", $"ITDL({shortTag}) rechazado: id_tactico_remitente fuera de Plan CSV (IP {senderIp}).");
            return false;
        }

        return true;
    }

    private async Task BridgeRawFrameSafeAsync(byte[] rawData, bool toWan)
    {
        try
        {
            if (!IsGatewayActive)
                return;

            bool sent = toWan
                ? await _wanTransport.SendAsync(rawData, CancellationToken.None).ConfigureAwait(false)
                : await _rfTransport.SendAsync(rawData, CancellationToken.None).ConfigureAwait(false);

            if (sent)
            {
                RecordBridgeLog(toWan);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL GW] Error puenteando trama ({(toWan ? "RF->WAN" : "WAN->RF")}): {ex.Message}");
        }
    }

    private void RecordBridgeLog(bool toWan)
    {
        if (toWan)
            Interlocked.Increment(ref _bridgedRfToWanCounter);
        else
            Interlocked.Increment(ref _bridgedWanToRfCounter);

        DateTime now = DateTime.UtcNow;
        if ((now - _lastBridgeLogUtc) >= BridgeLogInterval)
        {
            _lastBridgeLogUtc = now;
            int rfToWan = Interlocked.Exchange(ref _bridgedRfToWanCounter, 0);
            int wanToRf = Interlocked.Exchange(ref _bridgedWanToRfCounter, 0);
            if (rfToWan > 0 || wanToRf > 0)
            {
                _logService.Log("GW", $"Puenteo Split Horizon: RF->WAN {rfToWan} | WAN->RF {wanToRf} trama(s)");
            }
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

    private void TrackRfGatewayPeer(string idTacticoHex, string nameCpa, string senderIp, int statusCode)
    {
        bool isGateway = (statusCode & (int)NodeStatusFlag.NodeStatusGateway) != 0;
        if (isGateway)
        {
            _rfGatewayPeers[idTacticoHex] = new RfGatewayPeer(idTacticoHex, nameCpa, senderIp, DateTime.UtcNow);
        }
        else
        {
            _rfGatewayPeers.TryRemove(idTacticoHex, out _);
        }

        EvaluateDualGatewayState();
    }

    private void SweepExpiredRfGatewayPeers()
    {
        if (_rfGatewayPeers.IsEmpty)
            return;

        int timeoutSec = Math.Clamp(
            _options.PresenceTimeoutSeconds,
            ItdlConstants.MinPresenceTimeoutSeconds,
            ItdlConstants.MaxPresenceTimeoutSeconds);

        DateTime nowUtc = DateTime.UtcNow;
        foreach (KeyValuePair<string, RfGatewayPeer> kv in _rfGatewayPeers)
        {
            if ((nowUtc - kv.Value.LastSeenUtc).TotalSeconds >= timeoutSec)
            {
                _rfGatewayPeers.TryRemove(kv);
            }
        }
    }

    private void EvaluateDualGatewayState()
    {
        bool shouldFireEvent = false;
        bool nextDetected = false;
        string? nextMessage = null;
        string? logCategory = null;
        string? logText = null;

        lock (_dualGwSync)
        {
            if (!UsesRf(ActiveLinkMode))
            {
                if (_isDualGatewayDetected)
                {
                    Volatile.Write(ref _isDualGatewayDetected, false);
                    Volatile.Write(ref _dualGatewayAlertMessage, null);
                    _lastDualGatewaySignature = string.Empty;
                    shouldFireEvent = true;
                    nextDetected = false;
                    nextMessage = null;
                }
            }
            else
            {
                RfGatewayPeer[] remotePeers = _rfGatewayPeers.Values
                    .OrderBy(p => p.NameCpa, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                bool localIsGw = IsGatewayActive;
                int totalRfGateways = (localIsGw ? 1 : 0) + remotePeers.Length;

                if (totalRfGateways >= 2)
                {
                    string signature = (localIsGw ? "LOCAL+" : string.Empty) +
                        string.Join(",", remotePeers.Select(p => p.IdTacticoHex));

                    string peersDesc = string.Join(", ", remotePeers.Select(p => $"{p.NameCpa} ({p.LastIp})"));
                    string msg = localIsGw
                        ? $"⚠ DOBLE PASARELA RF ({totalRfGateways}): {peersDesc} — Coordinar relevo manual."
                        : $"⚠ DOBLE PASARELA EN MALLA RF ({totalRfGateways}): {peersDesc} — Informar al mando.";

                    if (!_isDualGatewayDetected || !string.Equals(_lastDualGatewaySignature, signature, StringComparison.Ordinal))
                    {
                        Volatile.Write(ref _isDualGatewayDetected, true);
                        Volatile.Write(ref _dualGatewayAlertMessage, msg);
                        _lastDualGatewaySignature = signature;
                        shouldFireEvent = true;
                        nextDetected = true;
                        nextMessage = msg;
                        logCategory = "GW-ALERT";
                        logText = msg;
                    }
                }
                else if (_isDualGatewayDetected)
                {
                    Volatile.Write(ref _isDualGatewayDetected, false);
                    Volatile.Write(ref _dualGatewayAlertMessage, null);
                    _lastDualGatewaySignature = string.Empty;
                    shouldFireEvent = true;
                    nextDetected = false;
                    nextMessage = null;
                    logCategory = "GW";
                    logText = "Conflicto de doble pasarela RF despejado (< 2 pasarelas activas en malla RF).";
                }
            }
        }

        if (logCategory is not null && logText is not null)
        {
            _logService.Log(logCategory, logText);
        }

        if (shouldFireEvent)
        {
            DualGatewayAlertChanged?.Invoke(nextDetected, nextMessage);
        }
    }

    private void ClearDualGatewayState()
    {
        _rfGatewayPeers.Clear();

        bool wasDetected;
        lock (_dualGwSync)
        {
            wasDetected = _isDualGatewayDetected;
            Volatile.Write(ref _isDualGatewayDetected, false);
            Volatile.Write(ref _dualGatewayAlertMessage, null);
            _lastDualGatewaySignature = string.Empty;
        }

        if (wasDetected)
        {
            DualGatewayAlertChanged?.Invoke(false, null);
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
                SweepExpiredRfGatewayPeers();
                EvaluateDualGatewayState();
                EvaluateCotHeartbeatWatchdog();
                _ivCache.PruneExpired();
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
                _rfGatewayPeers.TryRemove(kv.Key, out _);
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
        if (!UsesWan(ActiveLinkMode) || !_wanTransport.IsRunning || string.IsNullOrEmpty(ActiveCotIpWan))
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

    private static bool UsesRf(ItdlLinkMode mode) => mode is ItdlLinkMode.Rf or ItdlLinkMode.RfWan;

    private static bool UsesWan(ItdlLinkMode mode) => mode is ItdlLinkMode.Wan or ItdlLinkMode.RfWan;

    private static bool IsNominalGatewayMode(string? modoComns)
    {
        if (string.IsNullOrWhiteSpace(modoComns))
            return false;

        string normalized = modoComns.Trim().ToUpperInvariant();
        return normalized is "RF_WAN" or "RF/WAN" or "RF/WAN_HUB_1" or "RF/WAN_HUB_2" or "RF_WAN_HUB_1" or "RF_WAN_HUB_2";
    }

    private static string? FormatHybridLocalIp(string? rfIp, string? wanIp)
    {
        bool hasRf = !string.IsNullOrWhiteSpace(rfIp);
        bool hasWan = !string.IsNullOrWhiteSpace(wanIp);

        if (hasRf && hasWan)
            return $"{rfIp} | {wanIp}";

        if (hasRf)
            return rfIp;

        if (hasWan)
            return wanIp;

        return null;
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
