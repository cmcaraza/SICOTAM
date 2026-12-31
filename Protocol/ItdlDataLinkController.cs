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

    private readonly IItdlNetworkTransport _transport;
    private readonly IItdlFrameBuilder _frameBuilder;
    private readonly IItdlFrameParser _frameParser;
    private readonly IPlanComnsRegistry _registry;
    private readonly ItdlNetworkOptions _options;
    private readonly INetworkSettingsService _networkSettings;
    private readonly IWifiNetworkMonitorService _wifiMonitor;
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
    private int _activePort;
    private int _activeMulticastTtl;
    private int _activeHeartbeatIntervalMs;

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

    public bool IsRunning => _transport.IsRunning;
    public bool IsBftTransmitting => Volatile.Read(ref _isBftTransmitting);
    public string? LocalIpHost { get; private set; }
    public string? LocalNameCpa { get; private set; }

    public ItdlDataLinkController(
        IItdlNetworkTransport transport,
        IItdlFrameBuilder frameBuilder,
        IItdlFrameParser frameParser,
        IPlanComnsRegistry registry,
        ItdlNetworkOptions options,
        INetworkSettingsService networkSettings,
        IWifiNetworkMonitorService wifiMonitor,
        IItdlBackgroundService backgroundService,
        ITacticalLogService logService)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _frameBuilder = frameBuilder ?? throw new ArgumentNullException(nameof(frameBuilder));
        _frameParser = frameParser ?? throw new ArgumentNullException(nameof(frameParser));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _networkSettings = networkSettings ?? throw new ArgumentNullException(nameof(networkSettings));
        _wifiMonitor = wifiMonitor ?? throw new ArgumentNullException(nameof(wifiMonitor));
        _backgroundService = backgroundService ?? throw new ArgumentNullException(nameof(backgroundService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        _transport.DatagramReceived += OnDatagramReceived;
        _transport.TransportError += msg =>
        {
            _logService.Log("RED-ERR", msg);
            StatusChanged?.Invoke($"[ERROR RED] {msg}");
        };

        _wifiMonitor.WifiReady += OnWifiReady;
        _wifiMonitor.WifiLost += OnWifiLost;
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
        _autoReconnectEnabled = true;
        _networkSettings.LoadIntoOptions();
        StartPresenceSweepIfNeeded();

        _backgroundService.Start("Enlace ITDL iniciando. Esperando red Wi-Fi táctica...");
        _wifiMonitor.StartMonitoring();

        if (!_wifiMonitor.IsWifiBound)
        {
            const string waitMsg = "Monitor Wi-Fi activo. Esperando enlace con la red Wi-Fi táctica...";
            _logService.Log("RED", waitMsg);
            StatusChanged?.Invoke(waitMsg);
            return false;
        }

        return await EnsureConnectedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
    }

    public void Stop()
    {
        _autoReconnectEnabled = false;
        _wifiMonitor.StopMonitoring();
        StopPresenceSweepAndClear();

        _lifecycleLock.Wait();
        try
        {
            StopTransportOnly();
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
                bool needsTransportRestart;
                bool needsHeartbeatRestart;

                await _lifecycleLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (!_autoReconnectEnabled || !IsRunning)
                        return;

                    needsTransportRestart =
                        !string.Equals(_activeMulticastAddress, _options.MulticastAddress, StringComparison.OrdinalIgnoreCase) ||
                        _activePort != _options.Port ||
                        _activeMulticastTtl != _options.MulticastTtl;

                    needsHeartbeatRestart = _activeHeartbeatIntervalMs != _options.HeartbeatIntervalMs;

                    if (!needsTransportRestart && needsHeartbeatRestart)
                    {
                        RestartHeartbeatLoopLocked(CancellationToken.None);
                        _logService.Log(
                            "RED",
                            $"Heartbeat ITDL actualizado en caliente: {_options.HeartbeatIntervalMs} ms | Timeout presencia: {_options.PresenceTimeoutSeconds} s");
                        return;
                    }
                }
                finally
                {
                    _lifecycleLock.Release();
                }

                if (needsTransportRestart)
                {
                    bool restarted = await EnsureConnectedAsync(forceRestart: true, CancellationToken.None).ConfigureAwait(false);
                    if (restarted)
                    {
                        _logService.Log(
                            "RED",
                            $"Red ITDL reconfigurada en caliente -> {_options.MulticastAddress}:{_options.Port} (TTL {_options.MulticastTtl}, HB {_options.HeartbeatIntervalMs} ms, Timeout {_options.PresenceTimeoutSeconds} s)");
                    }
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
        if (!_autoReconnectEnabled)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await EnsureConnectedAsync(forceRestart, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logService.Log("RED-ERR", $"Error al reconectar Wi-Fi: {ex.Message}");
            }
        });
    }

    private void OnWifiLost()
    {
        if (!_autoReconnectEnabled)
            return;

        _ = Task.Run(async () =>
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsRunning || !string.IsNullOrEmpty(LocalIpHost))
                {
                    StopTransportOnly();
                    _backgroundService.UpdateStatus("Wi-Fi desconectado. Esperando reconexión...");
                    const string lostMsg = "Wi-Fi desconectado. Enlace ITDL pausado en espera de reconexión...";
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

    private async Task<bool> EnsureConnectedAsync(bool forceRestart, CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_autoReconnectEnabled)
                return false;

            if (!_wifiMonitor.IsWifiBound)
            {
                if (IsRunning)
                    StopTransportOnly();

                _backgroundService.UpdateStatus("Esperando enlace con red Wi-Fi táctica...");
                return false;
            }

            var localIps = _transport.GetAvailableIpv4Addresses();
            if (localIps.Count == 0)
            {
                if (IsRunning)
                    StopTransportOnly();

                _backgroundService.UpdateStatus("Sin dirección IPv4 activa en Wi-Fi...");
                const string noIpMsg = "Sin dirección IPv4 activa en Wi-Fi. Esperando asignación...";
                _logService.Log("RED", noIpMsg);
                StatusChanged?.Invoke(noIpMsg);
                return false;
            }

            IPAddress? matchedIp = null;
            foreach (var ip in localIps)
            {
                if (_registry.GetMissionKeyForIp(ip.ToString()) is not null)
                {
                    matchedIp = ip;
                    break;
                }
            }

            if (matchedIp is null)
            {
                if (IsRunning)
                    StopTransportOnly();

                string detected = string.Join(", ", localIps.Select(ip => ip.ToString()));
                _backgroundService.UpdateStatus("IP local no autorizada en el Plan CSV.");
                string unauthMsg = $"IP local ({detected}) no está en el Plan de Comunicaciones.";
                _logService.Log("RED-ERR", unauthMsg);
                StatusChanged?.Invoke(unauthMsg);
                return false;
            }

            string matchedIpStr = matchedIp.ToString();

            if (!forceRestart && IsRunning &&
                string.Equals(LocalIpHost, matchedIpStr, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            StopTransportOnly();

            bool started = await _transport.StartAsync(matchedIp, cancellationToken).ConfigureAwait(false);
            if (!started)
                return false;

            LocalIpHost = matchedIpStr;
            byte[]? myId = _registry.GetIdTacticoForIp(LocalIpHost);
            LocalNameCpa = myId is not null ? _registry.GetNameCpaByIdTactico(myId) : "LOCAL";

            _activeMulticastAddress = _options.MulticastAddress;
            _activePort = _options.Port;
            _activeMulticastTtl = _options.MulticastTtl;
            RestartHeartbeatLoopLocked(cancellationToken);

            _backgroundService.UpdateStatus(
                $"ITDL ACTIVO: {LocalNameCpa} ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port}");

            string activeMsg =
                $"ITDL ACTIVO ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port} | HB {_options.HeartbeatIntervalMs} ms | TO {_options.PresenceTimeoutSeconds} s";
            _logService.Log("RED", activeMsg);
            StatusChanged?.Invoke(activeMsg);

            return true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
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

    private void StopTransportOnly()
    {
        try { _heartbeatCts?.Cancel(); } catch { }
        try { _heartbeatCts?.Dispose(); } catch { }
        _heartbeatCts = null;

        _transport.Stop();
        LocalIpHost = null;
        LocalNameCpa = null;
        _activeMulticastAddress = string.Empty;
        _activePort = 0;
        _activeMulticastTtl = 0;
        _activeHeartbeatIntervalMs = 0;
    }

    private int BuildLocalStatusCode()
    {
        int flags = (int)NodeStatusFlag.NodeStatusOnline | (int)NodeStatusFlag.NodeStatusRf;
        if (Volatile.Read(ref _isBftTransmitting))
        {
            flags |= (int)NodeStatusFlag.NodeStatusBftTx;
        }

        return flags;
    }

    public async Task<bool> SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        if (!IsRunning || string.IsNullOrEmpty(LocalIpHost))
            return false;

        byte[]? missionKey = _registry.GetMissionKeyForIp(LocalIpHost);
        byte[]? myIdTactico = _registry.GetIdTacticoForIp(LocalIpHost);

        if (missionKey is null || myIdTactico is null)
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

        return await _transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SendChatAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (!IsRunning || string.IsNullOrEmpty(LocalIpHost))
        {
            _logService.Log("TX-ERR", "ITDL(MSJ) no enviado: enlace inactivo o sin Wi-Fi táctico.");
            return false;
        }

        byte[]? missionKey = _registry.GetMissionKeyForIp(LocalIpHost);
        byte[]? myIdTactico = _registry.GetIdTacticoForIp(LocalIpHost);

        if (missionKey is null || myIdTactico is null)
        {
            _logService.Log("TX-ERR", "ITDL(MSJ) abortado: sin llave de misión o identidad local.");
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

        bool sent = await _transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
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
        if (string.IsNullOrEmpty(LocalIpHost))
            return;

        byte[]? myIdTactico = _registry.GetIdTacticoForIp(LocalIpHost);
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
        if (!IsRunning || string.IsNullOrEmpty(LocalIpHost))
        {
            if (!suppressLogs)
                _logService.Log("TX-ERR", $"ITDL({shortTag}) no enviado: enlace inactivo o sin Wi-Fi táctico.");
            return false;
        }

        byte[]? missionKey = _registry.GetMissionKeyForIp(LocalIpHost);
        if (missionKey is null)
        {
            if (!suppressLogs)
                _logService.Log("TX-ERR", $"ITDL({shortTag}) abortado: sin llave de misión activa.");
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

        bool sent = await _transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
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

    private void OnDatagramReceived(byte[] rawData, string senderIp)
    {
        if (!string.IsNullOrEmpty(LocalIpHost) &&
            string.Equals(senderIp, LocalIpHost, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        byte[]? missionKey = _registry.GetMissionKeyForIp(senderIp);
        if (missionKey is null)
        {
            _logService.Log("RX-ERR", $"ITDL trama bloqueada (IP {senderIp} fuera de Plan)");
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
                        if (idBytes.Length > 0)
                        {
                            string idHex = Convert.ToHexString(idBytes);
                            TacticalNode? knownNode = _registry.GetNodeByIdTacticoHex(idHex);
                            string nameCpa = knownNode?.NameCpa ?? "DESCONOCIDO";
                            string role = knownNode?.Role ?? string.Empty;
                            int statusCode = hb.StatusCode != 0
                                ? hb.StatusCode
                                : (int)NodeStatusFlag.NodeStatusOnline;

                            RegisterActiveNodeHeartbeat(idHex, nameCpa, role, senderIp, statusCode);
                            RecordHeartbeatLog();
                            HeartbeatReceived?.Invoke(nameCpa, senderIp, idBytes);
                        }
                        break;
                    }

                case ItdlMessageType.Chat:
                    {
                        var chat = TacticalChat.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        byte[] idBytes = chat.IdTactico.ToByteArray();
                        string nameCpa = _registry.GetNameCpaByIdTactico(idBytes);
                        _logService.Log("RX", $"ITDL(MSJ) recibido ({rawData.Length} B)");
                        ChatReceived?.Invoke(nameCpa, senderIp, chat);
                        break;
                    }

                case ItdlMessageType.Track:
                    {
                        var track = TacticalTrack.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!track.IdTactico.IsEmpty)
                        {
                            RecordTrackLog(rawData.Length);
                            TrackReceived?.Invoke(track, senderIp);
                        }
                        break;
                    }

                case ItdlMessageType.Poi:
                    {
                        var poi = PointOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!poi.IdTactico.IsEmpty)
                        {
                            _logService.Log("RX", $"ITDL(POI) recibido ({rawData.Length} B)");
                            PoiReceived?.Invoke(poi, senderIp);
                        }
                        break;
                    }

                case ItdlMessageType.Aoi:
                    {
                        var aoi = AreaOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!aoi.IdTactico.IsEmpty)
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

    public void Dispose()
    {
        _transport.DatagramReceived -= OnDatagramReceived;
        _wifiMonitor.WifiReady -= OnWifiReady;
        _wifiMonitor.WifiLost -= OnWifiLost;
        _networkSettings.SettingsChanged -= OnNetworkSettingsChanged;
        Stop();
        _wifiMonitor.Dispose();
        _lifecycleLock.Dispose();
    }
}