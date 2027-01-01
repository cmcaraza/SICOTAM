using Google.Protobuf;
using Itzamna.Itdl;
using SICOTAM.Models;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Protocol;

namespace SICOTAM.Services;

public sealed class OwnPositionBftService : IOwnPositionBftService
{
    private const double MovingMinDistanceMeters = ItdlConstants.BftMovingMinDistanceMeters;
    private static readonly TimeSpan MovingTxInterval = TimeSpan.FromSeconds(ItdlConstants.BftMovingTxIntervalSeconds);
    private static readonly TimeSpan StationaryTxInterval = TimeSpan.FromSeconds(ItdlConstants.BftStationaryTxIntervalSeconds);
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(ItdlConstants.BftSignalLossAlertSeconds);
    private static readonly TimeSpan SummaryLogInterval = TimeSpan.FromSeconds(ItdlConstants.BftSummaryLogIntervalSeconds);

    private readonly IItdlController _itdlController;
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly ITacticalCatalogService _catalogService;
    private readonly ITacticalLogService _logService;
    private readonly IItdlBackgroundService _backgroundService;
    private readonly object _sync = new();

    private CancellationTokenSource? _loopCts;
    private DateTime _sessionStartedUtc = DateTime.MinValue;
    private DateTime _lastAnyFixUtc = DateTime.MinValue;
    private DateTime _lastGnssFixUtc = DateTime.MinValue;
    private DateTime _lastTxUtc = DateTime.MinValue;
    private DateTime _lastSummaryLogUtc = DateTime.MinValue;

    private GpsPosition? _latestGnssFix;
    private (double Lat, double Lon)? _lastTxPoint;
    private int _txCountInWindow;
    private bool _txInFlight;
    private string _lastAlertReason = string.Empty;
    private string _lastNotificationTag = string.Empty;

    public event Action? StateChanged;

    public bool IsBftEnabled { get; private set; }
    public bool IsExternalGpsSource { get; private set; }
    public bool CanUseBft => !IsExternalGpsSource;
    public bool IsSignalLost { get; private set; }
    public OwnPositionVisualState CurrentVisualState { get; private set; } = OwnPositionVisualState.Silent;
    public string StatusSummary { get; private set; } = "BFT en silencio (solo posición local).";
    public string? AlertBannerText { get; private set; }

    public OwnPositionBftService(
        IItdlController itdlController,
        IPlanComnsRegistry planRegistry,
        ITacticalCatalogService catalogService,
        ITacticalLogService logService,
        IItdlBackgroundService backgroundService)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        _backgroundService = backgroundService ?? throw new ArgumentNullException(nameof(backgroundService));

        _itdlController.StatusChanged += OnItdlStatusChanged;
    }

    public void StartSession()
    {
        lock (_sync)
        {
            StopLoopLocked();

            IsBftEnabled = false; // OPSEC: siempre arranca en silencio
            IsSignalLost = false;
            _sessionStartedUtc = DateTime.UtcNow;
            _lastAnyFixUtc = DateTime.MinValue;
            _lastGnssFixUtc = DateTime.MinValue;
            _lastTxUtc = DateTime.MinValue;
            _lastSummaryLogUtc = DateTime.UtcNow;
            _latestGnssFix = null;
            _lastTxPoint = null;
            _txCountInWindow = 0;
            _lastAlertReason = string.Empty;
            _lastNotificationTag = string.Empty;

            _loopCts = new CancellationTokenSource();
            CancellationToken token = _loopCts.Token;
            _ = Task.Run(() => MonitorLoopAsync(token));

            EvaluateStateLocked(DateTime.UtcNow, out _);
        }

        StateChanged?.Invoke();
    }

    public void StopSession()
    {
        lock (_sync)
        {
            StopLoopLocked();
            IsBftEnabled = false;
            IsSignalLost = false;
            _latestGnssFix = null;
            _lastTxPoint = null;
            _txCountInWindow = 0;
            _lastAlertReason = string.Empty;
            _lastNotificationTag = string.Empty;
            CurrentVisualState = OwnPositionVisualState.Silent;
            StatusSummary = "BFT en silencio (solo posición local).";
            AlertBannerText = null;
        }

        StateChanged?.Invoke();
    }

    public void ResetForPlanRotation()
    {
        bool wasEnabled;
        lock (_sync)
        {
            wasEnabled = IsBftEnabled;
            IsBftEnabled = false;
            _lastTxUtc = DateTime.MinValue;
            _lastTxPoint = null;
            _txCountInWindow = 0;
            _lastAlertReason = string.Empty;
            EvaluateStateLocked(DateTime.UtcNow, out _);
        }

        if (wasEnabled)
        {
            _logService.Log("BFT", "BFT desactivado automáticamente tras rotación de Plan CSV (OPSEC).");
            SyncForegroundNotification();
        }

        StateChanged?.Invoke();
    }

    public void SetGpsSource(bool isExternalHarris)
    {
        bool disabledAutomatically = false;
        lock (_sync)
        {
            IsExternalGpsSource = isExternalHarris;
            _lastAnyFixUtc = DateTime.MinValue;
            _sessionStartedUtc = DateTime.UtcNow;

            if (isExternalHarris && IsBftEnabled)
            {
                IsBftEnabled = false;
                _lastTxUtc = DateTime.MinValue;
                _lastTxPoint = null;
                _txCountInWindow = 0;
                disabledAutomatically = true;
            }

            EvaluateStateLocked(DateTime.UtcNow, out _);
        }

        if (disabledAutomatically)
        {
            _logService.Log("BFT", "BFT apagado automáticamente: GPS Externo (Harris) ya reporta por :10011.");
            SyncForegroundNotification();
        }

        StateChanged?.Invoke();
    }

    public void OnPositionFixReceived(GpsPosition position, bool isExternalHarris)
    {
        bool notify;
        lock (_sync)
        {
            if (isExternalHarris != IsExternalGpsSource)
                return;

            DateTime now = DateTime.UtcNow;
            _lastAnyFixUtc = now;

            if (!isExternalHarris)
            {
                bool isRealGnss = string.Equals(position.Provider, "GNSS", StringComparison.OrdinalIgnoreCase);
                if (isRealGnss)
                {
                    _lastGnssFixUtc = now;
                    _latestGnssFix = position;
                }
            }

            EvaluateStateLocked(now, out notify);
        }

        if (notify)
        {
            SyncForegroundNotification();
            StateChanged?.Invoke();
        }
    }

    public BftToggleResult ToggleBft() => TrySetBftEnabled(!IsBftEnabled);

    public BftToggleResult TrySetBftEnabled(bool enable)
    {
        if (!enable)
        {
            bool changed;
            lock (_sync)
            {
                changed = IsBftEnabled;
                IsBftEnabled = false;
                _txCountInWindow = 0;
                _lastTxUtc = DateTime.MinValue;
                _lastTxPoint = null;
                _lastAlertReason = string.Empty;
                EvaluateStateLocked(DateTime.UtcNow, out _);
            }

            if (changed)
            {
                _logService.Log("BFT", "BFT detenido por operador (Silencio TX).");
                SyncForegroundNotification();
            }

            StateChanged?.Invoke();
            return new BftToggleResult(true, false, "BFT desactivado (Silencio TX).");
        }

        // Validación 1: prohibido en GPS Externo (Harris)
        if (IsExternalGpsSource)
        {
            return new BftToggleResult(
                false,
                false,
                "BFT bloqueado en GPS Externo: el radio Harris ya reporta tu posición.");
        }

        // Validación 2: requiere identidad autorizada en el Plan CSV (Mapa 1 RF o Mapa 2 WAN) y enlace activo
        if (!_itdlController.IsRunning || _itdlController.LocalIdTactico is not { Length: > 0 })
        {
            return new BftToggleResult(
                false,
                false,
                "BFT requiere enlace ITDL activo e IP autorizada en el Plan CSV.");
        }

        lock (_sync)
        {
            IsBftEnabled = true;
            _lastTxUtc = DateTime.MinValue;
            _lastTxPoint = null;
            _txCountInWindow = 0;
            _lastSummaryLogUtc = DateTime.UtcNow;
            _lastAlertReason = string.Empty;
            EvaluateStateLocked(DateTime.UtcNow, out _);
        }

        _logService.Log("BFT", "BFT ACTIVADO (solo GNSS · 5s en movimiento / 30s estacionario).");
        SyncForegroundNotification();
        StateChanged?.Invoke();

        // Intentar primer envío inmediato si ya hay GNSS fresco
        _ = TrySendIfDueAsync(DateTime.UtcNow, CancellationToken.None);

        return new BftToggleResult(true, true, "✓ BFT ACTIVADO (5s mov · 30s quieto)");
    }

    private void OnItdlStatusChanged(string _)
    {
        bool notify;
        lock (_sync)
        {
            EvaluateStateLocked(DateTime.UtcNow, out notify);
        }

        if (notify)
        {
            SyncForegroundNotification();
            StateChanged?.Invoke();
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                DateTime now = DateTime.UtcNow;
                bool notify;
                bool shouldCheckTx;
                string? minuteSummaryLog = null;

                lock (_sync)
                {
                    EvaluateStateLocked(now, out notify);
                    shouldCheckTx = IsBftEnabled && !_txInFlight;

                    if (IsBftEnabled && (now - _lastSummaryLogUtc) >= SummaryLogInterval)
                    {
                        _lastSummaryLogUtc = now;
                        if (_txCountInWindow > 0)
                        {
                            minuteSummaryLog = $"Tx Posición por ITDL: {_txCountInWindow} trama(s) en el último min (GNSS)";
                            _txCountInWindow = 0;
                        }
                    }
                }

                if (minuteSummaryLog is not null)
                {
                    _logService.Log("BFT", minuteSummaryLog);
                }

                if (notify)
                {
                    SyncForegroundNotification();
                    StateChanged?.Invoke();
                }

                if (shouldCheckTx)
                {
                    await TrySendIfDueAsync(now, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TrySendIfDueAsync(DateTime nowUtc, CancellationToken ct)
    {
        GpsPosition? fixToSend = null;
        byte[]? localId = null;
        string? localCallSign = null;

        lock (_sync)
        {
            if (_txInFlight || !IsBftEnabled || IsExternalGpsSource)
                return;

            if (!_itdlController.IsRunning || _itdlController.LocalIdTactico is not { Length: > 0 } currentId)
                return;

            if (_latestGnssFix is null || (nowUtc - _lastGnssFixUtc) > SignalTimeout)
                return;

            bool isFirstTx = _lastTxUtc == DateTime.MinValue || _lastTxPoint is null;
            bool shouldSend = false;

            if (isFirstTx)
            {
                shouldSend = true;
            }
            else
            {
                TimeSpan sinceLastTx = nowUtc - _lastTxUtc;
                double movedMeters = CalculateHaversineMeters(
                    _lastTxPoint!.Value.Lat,
                    _lastTxPoint.Value.Lon,
                    _latestGnssFix.Latitude,
                    _latestGnssFix.Longitude);

                if (movedMeters >= MovingMinDistanceMeters && sinceLastTx >= MovingTxInterval)
                {
                    shouldSend = true;
                }
                else if (sinceLastTx >= StationaryTxInterval)
                {
                    shouldSend = true;
                }
            }

            if (!shouldSend)
                return;

            _txInFlight = true;
            fixToSend = _latestGnssFix;
            localId = currentId.ToArray();
            localCallSign = _itdlController.LocalNameCpa;
        }

        try
        {
            TacticalTrack? track = BuildOwnBftTrack(fixToSend!, localId!, localCallSign);
            if (track is null)
                return;

            bool sent = await _itdlController.SendBftPositionAsync(track, ct).ConfigureAwait(false);
            if (sent)
            {
                lock (_sync)
                {
                    _lastTxUtc = DateTime.UtcNow;
                    _lastTxPoint = (fixToSend!.Latitude, fixToSend.Longitude);
                    _txCountInWindow++;
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                _txInFlight = false;
            }
        }
    }

    private TacticalTrack? BuildOwnBftTrack(GpsPosition fix, byte[] myId, string? localCallSign)
    {
        if (myId is not { Length: > 0 })
            return null;

        string callSign = string.IsNullOrWhiteSpace(localCallSign) ? "LOCAL" : localCallSign.Trim();
        string role = _planRegistry.GetNodeByNameCpa(callSign)?.Role ?? "TIERRA";
        string dimName = ResolveDimensionFromRole(role);

        if (!_catalogService.TryComputeHash(TacticalCatalogType.DimencionBatalla, dimName, out _, out byte[] dimHash, out _, out _) ||
            !_catalogService.TryComputeHash(TacticalCatalogType.TrackIdentity, "AMIGO", out _, out byte[] idHash, out _, out _) ||
            !_catalogService.TryComputeHash(TacticalCatalogType.ClassTrack, "UNIDADPROPIA", out _, out byte[] classHash, out _, out _))
        {
            return null;
        }

        float altitudeFt = fix.Altitude.HasValue ? (float)(fix.Altitude.Value * 3.28084) : 0f;
        float speedKnots = fix.Speed.HasValue ? (float)(fix.Speed.Value * 1.94384) : 0f;
        float courseDeg = fix.Course.HasValue ? (float)fix.Course.Value : 0f;

        return new TacticalTrack
        {
            IdTactico = ByteString.CopyFrom(myId),
            Mmsi = 0,
            TgtRepDesc = ByteString.CopyFrom(_catalogService.GetItdlSourceHash()),
            CatEuroCtl = 0,
            ClassTrack = ByteString.CopyFrom(classHash),
            IdentityTrack = ByteString.CopyFrom(idHash),
            DimBatTrack = ByteString.CopyFrom(dimHash),
            Mod1Track = 0,
            Mod2Track = 0,
            Mod3Track = 0,
            LatTrack = (float)fix.Latitude,
            LonTrack = (float)fix.Longitude,
            AltitudTrack = altitudeFt,
            CursoTrack = courseDeg,
            VelTrack = speedKnots,
            CallSignTrack = callSign.Length > 150 ? callSign[..150] : callSign,
            DescTrack = $"BFT SIMEDT (GNSS ±{fix.AccuracyMeters ?? 0:F0}m)"
        };
    }

    private void EvaluateStateLocked(DateTime nowUtc, out bool changed)
    {
        OwnPositionVisualState prevState = CurrentVisualState;
        bool prevLost = IsSignalLost;
        string prevSummary = StatusSummary;
        string? prevBanner = AlertBannerText;

        bool hasAnyFix = _lastAnyFixUtc != DateTime.MinValue;
        double secondsSinceAnyFix = hasAnyFix
            ? (nowUtc - _lastAnyFixUtc).TotalSeconds
            : (_sessionStartedUtc != DateTime.MinValue ? (nowUtc - _sessionStartedUtc).TotalSeconds : 0);

        bool hasGnssFix = _lastGnssFixUtc != DateTime.MinValue;
        double secondsSinceGnss = hasGnssFix
            ? (nowUtc - _lastGnssFixUtc).TotalSeconds
            : (_sessionStartedUtc != DateTime.MinValue ? (nowUtc - _sessionStartedUtc).TotalSeconds : 0);

        bool generalSignalLost = secondsSinceAnyFix >= SignalTimeout.TotalSeconds;

        if (IsExternalGpsSource)
        {
            IsSignalLost = generalSignalLost;
            if (generalSignalLost)
            {
                CurrentVisualState = OwnPositionVisualState.Alert;
                AlertBannerText = hasAnyFix
                    ? $"SIN NMEA HARRIS · {secondsSinceAnyFix:F0}s"
                    : "SIN SEÑAL NMEA HARRIS";
                StatusSummary = "GPS Externo (Harris) sin ráfagas NMEA recientes. BFT bloqueado.";
                LogAlertTransitionLocked("NO_NMEA", "Alerta: sin señal NMEA del radio Harris (>20s).");
            }
            else
            {
                CurrentVisualState = OwnPositionVisualState.Silent;
                AlertBannerText = null;
                StatusSummary = "GPS Externo (Harris) activo · BFT bloqueado (el radio reporta en :10011).";
                _lastAlertReason = string.Empty;
            }
        }
        else if (IsBftEnabled)
        {
            bool linkOk = _itdlController.IsRunning && _itdlController.LocalIdTactico is { Length: > 0 };
            bool gnssFresh = hasGnssFix && secondsSinceGnss < SignalTimeout.TotalSeconds;

            if (!linkOk)
            {
                IsSignalLost = !gnssFresh;
                CurrentVisualState = OwnPositionVisualState.Alert;
                AlertBannerText = "BFT SIN ENLACE ITDL";
                StatusSummary = "BFT en espera: sin enlace ITDL activo. Reanudará automáticamente.";
                LogAlertTransitionLocked("NO_LINK", "BFT pausado temporalmente: enlace ITDL inactivo.");
            }
            else if (!gnssFresh)
            {
                IsSignalLost = true;
                CurrentVisualState = OwnPositionVisualState.Alert;
                AlertBannerText = hasGnssFix
                    ? $"BFT SIN GNSS · {secondsSinceGnss:F0}s"
                    : "BFT ESPERA (SOLO GNSS)";
                StatusSummary = "BFT en espera: requiere satélites GNSS reales (ignora triangulación celular).";
                LogAlertTransitionLocked("NO_GNSS", "BFT en espera: sin fix satelital GNSS (>20s).");
            }
            else
            {
                IsSignalLost = false;
                CurrentVisualState = OwnPositionVisualState.Transmitting;
                AlertBannerText = null;
                StatusSummary = "BFT ACTIVO · Transmitiendo por ITDL (5s en movimiento / 30s quieto).";
                if (!string.IsNullOrEmpty(_lastAlertReason))
                {
                    _logService.Log("BFT", "BFT reanudado automáticamente (GNSS y enlace recuperados).");
                    _lastAlertReason = string.Empty;
                }
            }
        }
        else
        {
            IsSignalLost = generalSignalLost;
            if (generalSignalLost)
            {
                CurrentVisualState = OwnPositionVisualState.Alert;
                AlertBannerText = hasAnyFix
                    ? $"SIN FIX GPS · {secondsSinceAnyFix:F0}s"
                    : "SIN SEÑAL GPS";
                StatusSummary = "Alerta: sin fix GPS reciente (>20s). BFT en silencio.";
                LogAlertTransitionLocked("NO_GPS", "Alerta: pérdida de señal GPS (>20s).");
            }
            else
            {
                CurrentVisualState = OwnPositionVisualState.Silent;
                AlertBannerText = null;
                StatusSummary = "BFT en silencio (solo local · disponible con GPS Interno).";
                _lastAlertReason = string.Empty;
            }
        }

        changed = prevState != CurrentVisualState ||
                  prevLost != IsSignalLost ||
                  !string.Equals(prevSummary, StatusSummary, StringComparison.Ordinal) ||
                  !string.Equals(prevBanner, AlertBannerText, StringComparison.Ordinal);

        // Sincronizar bit NODE_STATUS_BFT_TX en NodeHeartbeat
        _itdlController.SetBftTransmitting(CurrentVisualState == OwnPositionVisualState.Transmitting);
    }

    private void LogAlertTransitionLocked(string reasonKey, string message)
    {
        if (string.Equals(_lastAlertReason, reasonKey, StringComparison.Ordinal))
            return;

        _lastAlertReason = reasonKey;
        _logService.Log("BFT-ALERT", message);
    }

    private void SyncForegroundNotification()
    {
        if (!_itdlController.IsRunning || string.IsNullOrWhiteSpace(_itdlController.LocalActiveIp))
            return;

        string name = _itdlController.LocalNameCpa ?? "LOCAL";
        string ip = _itdlController.LocalActiveIp;
        string modeLabel = _itdlController.ActiveLinkMode switch
        {
            ItdlLinkMode.Wan => "WAN",
            ItdlLinkMode.RfWan => _itdlController.IsGatewayActive
                ? "RF+WAN (GW)"
                : (_itdlController.IsRfRunning ? "RF+WAN (SOLO RF)" : "RF+WAN (SOLO WAN)"),
            _ => "RF"
        };

        string suffix = IsBftEnabled
            ? (CurrentVisualState == OwnPositionVisualState.Transmitting ? " · BFT TX ON" : " · BFT ESPERA")
            : string.Empty;

        string tag = $"{modeLabel}|{name}|{ip}|{suffix}";
        if (string.Equals(_lastNotificationTag, tag, StringComparison.Ordinal))
            return;

        _lastNotificationTag = tag;
        _backgroundService.UpdateStatus($"ITDL {modeLabel} activo: {name} ({ip}){suffix}");
    }

    private void StopLoopLocked()
    {
        try { _loopCts?.Cancel(); } catch { }
        try { _loopCts?.Dispose(); } catch { }
        _loopCts = null;
        _itdlController.SetBftTransmitting(false);
    }

    private static string ResolveDimensionFromRole(string? role)
    {
        string r = (role ?? string.Empty).Trim().ToUpperInvariant();
        if (r.Contains("TLATOANI") || r.Contains("HALCON") || r.Contains("HALCÓN") || r.Contains("AIR"))
            return "AIRE";
        if (r.Contains("MAR") || r.Contains("NAVAL") || r.Contains("BUQUE"))
            return "MAR";
        return "TIERRA";
    }

    private static double CalculateHaversineMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthRadiusMeters = 6_371_000.0;
        double dLat = (lat2 - lat1) * (Math.PI / 180.0);
        double dLon = (lon2 - lon1) * (Math.PI / 180.0);
        double rLat1 = lat1 * (Math.PI / 180.0);
        double rLat2 = lat2 * (Math.PI / 180.0);

        double sinLat = Math.Sin(dLat / 2.0);
        double sinLon = Math.Sin(dLon / 2.0);
        double a = (sinLat * sinLat) + (Math.Cos(rLat1) * Math.Cos(rLat2) * sinLon * sinLon);
        double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
        return EarthRadiusMeters * c;
    }

    public void Dispose()
    {
        _itdlController.StatusChanged -= OnItdlStatusChanged;
        StopSession();
    }
}