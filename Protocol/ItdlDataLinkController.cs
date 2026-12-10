using System.Net;
using Google.Protobuf;
using Itzamna.Itdl;
using SICOTAM.Services;

namespace SICOTAM.Protocol;

public sealed class ItdlDataLinkController : IItdlController
{
    private readonly IItdlNetworkTransport _transport;
    private readonly IItdlFrameBuilder _frameBuilder;
    private readonly IItdlFrameParser _frameParser;
    private readonly IPlanComnsRegistry _registry;
    private readonly ItdlNetworkOptions _options;
    private readonly IWifiNetworkMonitorService _wifiMonitor;
    private readonly IItdlBackgroundService _backgroundService;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _heartbeatCts;
    private bool _autoReconnectEnabled;

    public event Action<string>? StatusChanged;
    public event Action<string, string, byte[]>? HeartbeatReceived;
    public event Action<string, string, TacticalChat>? ChatReceived;
    public event Action<TacticalTrack, string>? TrackReceived;
    public event Action<PointOfInterest, string>? PoiReceived;
    public event Action<AreaOfInterest, string>? AoiReceived;

    public bool IsRunning => _transport.IsRunning;
    public string? LocalIpHost { get; private set; }
    public string? LocalNameCpa { get; private set; }

    public ItdlDataLinkController(
        IItdlNetworkTransport transport,
        IItdlFrameBuilder frameBuilder,
        IItdlFrameParser frameParser,
        IPlanComnsRegistry registry,
        ItdlNetworkOptions options,
        IWifiNetworkMonitorService wifiMonitor,
        IItdlBackgroundService backgroundService)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _frameBuilder = frameBuilder ?? throw new ArgumentNullException(nameof(frameBuilder));
        _frameParser = frameParser ?? throw new ArgumentNullException(nameof(frameParser));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _wifiMonitor = wifiMonitor ?? throw new ArgumentNullException(nameof(wifiMonitor));
        _backgroundService = backgroundService ?? throw new ArgumentNullException(nameof(backgroundService));

        _transport.DatagramReceived += OnDatagramReceived;
        _transport.TransportError += msg => StatusChanged?.Invoke($"[ERROR RED] {msg}");

        _wifiMonitor.WifiReady += OnWifiReady;
        _wifiMonitor.WifiLost += OnWifiLost;
        _backgroundService.StopRequested += OnBackgroundStopRequested;
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        _autoReconnectEnabled = true;

        // Arrancar el Foreground Service mientras la app está en primer plano (requisito Android 12+)
        _backgroundService.Start("Iniciando enlace táctico ITDL...");
        _wifiMonitor.StartMonitoring();

        // En Android esperamos al callback OnAvailable (obtiene la red Wi-Fi para Network.BindSocket)
        if (!_wifiMonitor.IsWifiBound)
        {
            const string waitingMsg = "Monitor Wi-Fi activo. Esperando enlace con la red Wi-Fi táctica...";
            StatusChanged?.Invoke(waitingMsg);
            _backgroundService.UpdateStatus("Esperando enlace con red Wi-Fi táctica...");
            return false;
        }

        return await EnsureConnectedAsync(forceRestart: true, cancellationToken).ConfigureAwait(false);
    }

    public void Stop()
    {
        _autoReconnectEnabled = false;
        _wifiMonitor.StopMonitoring();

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
                System.Diagnostics.Debug.WriteLine($"[ITDL AutoReconnect] Error al reconectar: {ex.Message}");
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
                    StatusChanged?.Invoke("Wi-Fi desconectado. Enlace ITDL pausado en espera de reconexión...");
                    _backgroundService.UpdateStatus("Wi-Fi táctico desconectado — esperando reconexión...");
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

            var localIps = _transport.GetAvailableIpv4Addresses();
            if (localIps.Count == 0)
            {
                if (IsRunning)
                    StopTransportOnly();

                StatusChanged?.Invoke("Sin dirección IPv4 activa en Wi-Fi. Esperando asignación...");
                _backgroundService.UpdateStatus("Sin IPv4 en Wi-Fi — esperando asignación...");
                return false;
            }

            // Buscar la interfaz cuya IP está autorizada en el Plan de Comunicaciones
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
                StatusChanged?.Invoke(
                    $"IP local ({detected}) no está en el Plan de Comunicaciones. Esperando IP autorizada...");
                _backgroundService.UpdateStatus("IP local no autorizada en el Plan de Comns...");
                return false;
            }

            string matchedIpStr = matchedIp.ToString();

            // Si ya estamos operando sobre esa misma IP y no se pidió reinicio forzado, no interrumpir
            if (!forceRestart && IsRunning &&
                string.Equals(LocalIpHost, matchedIpStr, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            StopTransportOnly();

            bool started = await _transport.StartAsync(matchedIp, cancellationToken).ConfigureAwait(false);
            if (!started)
            {
                _backgroundService.UpdateStatus("Error al abrir socket UDP — reintentando...");
                return false;
            }

            LocalIpHost = matchedIpStr;
            byte[]? myId = _registry.GetIdTacticoForIp(LocalIpHost);
            LocalNameCpa = myId is not null ? _registry.GetNameCpaByIdTactico(myId) : "LOCAL";

            _heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _ = Task.Run(() => HeartbeatLoopAsync(_heartbeatCts.Token));

            StatusChanged?.Invoke(
                $"Enlace ITDL ACTIVO como {LocalNameCpa} ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port} (HB cada {_options.HeartbeatIntervalMs} ms)");
            _backgroundService.UpdateStatus(
                $"ITDL ACTIVO: {LocalNameCpa} ({LocalIpHost}) -> {_options.MulticastAddress}:{_options.Port}");

            return true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void StopTransportOnly()
    {
        try { _heartbeatCts?.Cancel(); } catch { }
        try { _heartbeatCts?.Dispose(); } catch { }
        _heartbeatCts = null;

        _transport.Stop();
        LocalIpHost = null;
        LocalNameCpa = null;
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
            StatusCode = 1
        };

        byte[] payload = hb.ToByteArray();
        byte[] frame = _frameBuilder.BuildFrame(ItdlMessageType.Heartbeat, payload, missionKey);
        if (frame.Length == 0)
            return false;

        return await _transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SendChatAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text) || !IsRunning || string.IsNullOrEmpty(LocalIpHost))
            return false;

        byte[]? missionKey = _registry.GetMissionKeyForIp(LocalIpHost);
        byte[]? myIdTactico = _registry.GetIdTacticoForIp(LocalIpHost);

        if (missionKey is null || myIdTactico is null)
            return false;

        var chat = new TacticalChat
        {
            IdTactico = ByteString.CopyFrom(myIdTactico),
            IdMensaje = ByteString.CopyFrom(Guid.NewGuid().ToByteArray()),
            Mensaje = text.Trim(),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        byte[] payload = chat.ToByteArray();
        byte[] frame = _frameBuilder.BuildFrame(ItdlMessageType.Chat, payload, missionKey);
        if (frame.Length == 0)
            return false;

        return await _transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        await TrySendHeartbeatSafeAsync(ct).ConfigureAwait(false);

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_options.HeartbeatIntervalMs));
        try
        {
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL Tx - HB] Error transitorio enviando Heartbeat (el ciclo continuará): {ex.Message}");
        }
    }

    private void OnBackgroundStopRequested()
    {
        try
        {
            Stop();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL] Error deteniendo controlador tras cierre desde Recientes: {ex.Message}");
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
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL Rx] BLOQUEO: IP {senderIp} no está en el Plan de Comunicaciones.");
            return;
        }

        ItdlParseResult parsed = _frameParser.Parse(rawData, missionKey);
        if (!parsed.Success)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL Rx] ALERTA DE SEGURIDAD: Falló descifrado AES-GCM o AAD desde {senderIp}.");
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
                            string nameCpa = _registry.GetNameCpaByIdTactico(idBytes);
                            System.Diagnostics.Debug.WriteLine(
                                $"[ITDL Rx - HB] Latido autenticado de {nameCpa} ({senderIp})");
                            HeartbeatReceived?.Invoke(nameCpa, senderIp, idBytes);
                        }
                        break;
                    }

                case ItdlMessageType.Chat:
                    {
                        var chat = TacticalChat.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        byte[] idBytes = chat.IdTactico.ToByteArray();
                        string nameCpa = _registry.GetNameCpaByIdTactico(idBytes);
                        System.Diagnostics.Debug.WriteLine(
                            $"[ITDL Rx - Chat] {nameCpa} ({senderIp}): {chat.Mensaje}");
                        ChatReceived?.Invoke(nameCpa, senderIp, chat);
                        break;
                    }

                case ItdlMessageType.Track:
                    {
                        var track = TacticalTrack.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!track.IdTactico.IsEmpty)
                            TrackReceived?.Invoke(track, senderIp);
                        break;
                    }

                case ItdlMessageType.Poi:
                    {
                        var poi = PointOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!poi.IdTactico.IsEmpty)
                            PoiReceived?.Invoke(poi, senderIp);
                        break;
                    }

                case ItdlMessageType.Aoi:
                    {
                        var aoi = AreaOfInterest.Parser.ParseFrom(parsed.PlainProtobufPayload);
                        if (!aoi.IdTactico.IsEmpty)
                            AoiReceived?.Invoke(aoi, senderIp);
                        break;
                    }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ITDL Rx] Error deserializando Protobuf ({parsed.MessageType}) desde {senderIp}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _transport.DatagramReceived -= OnDatagramReceived;
        _wifiMonitor.WifiReady -= OnWifiReady;
        _wifiMonitor.WifiLost -= OnWifiLost;
        _backgroundService.StopRequested -= OnBackgroundStopRequested;
        Stop();
        _wifiMonitor.Dispose();
        _lifecycleLock.Dispose();
    }
}