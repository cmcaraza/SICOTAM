using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Google.Protobuf;
using Itzamna.Itdl;
using SICOTAM.Mapping;
using SICOTAM.Models;
using SICOTAM.Persistence;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Persistence.Entities;
using SICOTAM.Protocol;
using SICOTAM.Protocol.Nmea;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public sealed partial class CopViewModel : ObservableObject
{
    private readonly IItdlController _itdlController;
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly ITacticalCatalogService _catalogService;
    private readonly IMissionDatabaseService _missionDb;
    private readonly ITacticalLogService _logService;
    private readonly IAppNavigationService _navigationService;
    private readonly IOwnPositionBftService _bftService;

    private readonly ConcurrentDictionary<string, CopTrackItem> _tracksById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopPoiItem> _poisById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopAoiItem> _aoisById = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _ownTrailSync = new();
    private readonly List<(double Lon, double Lat)> _ownTrailPoints = [];
    private string? _ownTrackIdHex;

    private TacticalObjectKind _radialTargetKind;
    private string _radialTargetIdHex = string.Empty;
    private CancellationTokenSource? _feedbackCts;

    public ObservableCollection<CopTrackItem> Tracks { get; } = [];
    public ObservableCollection<CopPoiItem> Pois { get; } = [];
    public ObservableCollection<CopAoiItem> Aois { get; } = [];

    public event Action? TracksChanged;
    public event Action? PoisChanged;
    public event Action? AoisChanged;
    public event Action<IReadOnlyList<(double Lon, double Lat)>, bool>? ActiveTrailChanged;
    public event Action<IReadOnlyList<(double Lon, double Lat)>>? OwnTrailChanged;
    public event Action<double, double>? CenterOnCoordinatesRequested;
    public event Action? MapLabelsVisibilityChanged;
    public event Action<CopTrackItem>? EditTrackRequested;
    public event Action<CopPoiItem>? EditPoiRequested;
    public event Action<CopAoiItem>? EditAoiRequested;

    [ObservableProperty]
    private string _copSummaryText = "COP: 0T · 0P · 0A";

    [ObservableProperty]
    private bool _isSummaryPanelOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTracksTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsPoisTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsAoisTabSelected))]
    private CopSummaryTab _activeSummaryTab = CopSummaryTab.Tracks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedObject))]
    private TacticalSelectionCard? _selectedObject;

    [ObservableProperty]
    private bool _isActiveTrailVisible;

    [ObservableProperty]
    private bool _showMapLabels = true;

    [ObservableProperty]
    private bool _showOwnTrail = true;

    [ObservableProperty]
    private string _ownTrailStatusText = "Ruta propia: 0 puntos registrados (cada ≥ 5 m).";

    // Menú Radial tipo ATAK
    [ObservableProperty]
    private bool _isRadialMenuOpen;

    [ObservableProperty]
    private string _radialMenuTitle = string.Empty;

    [ObservableProperty]
    private string _radialMenuSubtitle = string.Empty;

    [ObservableProperty]
    private string _radialMenuSourceBadge = string.Empty;

    [ObservableProperty]
    private string _radialMenuTransmitText = "TX ITDL";

    [ObservableProperty]
    private string _selectedObjectActionText = "TX ITDL";

    // Aviso breve de confirmación / error TX
    [ObservableProperty]
    private bool _hasTxFeedback;

    [ObservableProperty]
    private bool _isTxFeedbackError;

    [ObservableProperty]
    private string _txFeedbackMessage = string.Empty;

    public bool IsTracksTabSelected => ActiveSummaryTab == CopSummaryTab.Tracks;
    public bool IsPoisTabSelected => ActiveSummaryTab == CopSummaryTab.Pois;
    public bool IsAoisTabSelected => ActiveSummaryTab == CopSummaryTab.Aois;
    public bool HasSelectedObject => SelectedObject is not null;

    public CopViewModel(
        IItdlController itdlController,
        IPlanComnsRegistry planRegistry,
        ITacticalCatalogService catalogService,
        IMissionDatabaseService missionDb,
        ITacticalLogService logService,
        IAppNavigationService navigationService,
        IOwnPositionBftService bftService)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _bftService = bftService ?? throw new ArgumentNullException(nameof(bftService));

        _itdlController.TrackReceived += OnTrackReceived;
        _itdlController.PoiReceived += OnPoiReceived;
        _itdlController.AoiReceived += OnAoiReceived;
        _bftService.StateChanged += OnBftStateChanged;
    }

    public IReadOnlyCollection<CopTrackItem> GetTracksSnapshot() => _tracksById.Values.ToArray();
    public IReadOnlyCollection<CopPoiItem> GetPoisSnapshot() => _poisById.Values.ToArray();
    public IReadOnlyCollection<CopAoiItem> GetAoisSnapshot() => _aoisById.Values.ToArray();

    public bool IsTrackInPlanRegistry(string? idTacticoHex) =>
        !string.IsNullOrWhiteSpace(idTacticoHex) &&
        _planRegistry.GetNodeByIdTacticoHex(idTacticoHex) is not null;

    public bool CanEditTrack(CopTrackItem? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.IdTacticoHex))
            return false;

        bool isOwn = track.IsOwnUnit || IsOwnTrackId(track.IdTacticoHex);
        bool existsInPlan = IsTrackInPlanRegistry(track.IdTacticoHex);
        return TacticalEditPolicy.IsEditableTrack(isOwn, track.ClassName, existsInPlan);
    }

    public bool CanEditAoi(CopAoiItem? aoi) =>
        aoi is not null && !string.IsNullOrWhiteSpace(aoi.IdTacticoHex) && aoi.CanEdit;

    public IReadOnlyList<(double Lon, double Lat)> GetOwnTrailSnapshot()
    {
        lock (_ownTrailSync)
        {
            return ShowOwnTrail ? _ownTrailPoints.ToArray() : Array.Empty<(double, double)>();
        }
    }

    partial void OnShowMapLabelsChanged(bool value) => MapLabelsVisibilityChanged?.Invoke();
    partial void OnShowOwnTrailChanged(bool value) => PublishOwnTrail();

    // ==================== POSICIÓN PROPIA Y BFT ====================

    public void UpdateOwnPosition(
        byte[] ownIdBytes,
        string callSign,
        string? role,
        double latitude,
        double longitude,
        double? altitudeMeters,
        double? speedMps,
        double? courseDegrees,
        bool isExternalHarris,
        double? accuracyMeters = null)
    {
        if (ownIdBytes is not { Length: > 0 })
            return;

        string idHex = Convert.ToHexString(ownIdBytes);
        string previousId = _ownTrackIdHex ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(previousId) &&
            !string.Equals(previousId, idHex, StringComparison.OrdinalIgnoreCase))
        {
            _tracksById.TryRemove(previousId, out _);
        }

        _ownTrackIdHex = idHex;

        double effectiveLat = latitude;
        double effectiveLon = longitude;
        double speed = speedMps ?? 0.0;
        float currentCourse = 0f;

        if (_tracksById.TryGetValue(idHex, out var existing))
        {
            currentCourse = existing.Course;

            // Zona muerta visual estando detenido: evita temblor de la flecha en pantalla
            if (!existing.IsRestored && speed < ItdlConstants.OwnArrowDeadzoneSpeedMps)
            {
                double moveMeters = CalculateHaversineMeters(existing.Latitude, existing.Longitude, latitude, longitude);
                double deadzoneMeters = Math.Max(
                    ItdlConstants.OwnArrowDeadzoneMinDistanceMeters,
                    (accuracyMeters ?? 0.0) * ItdlConstants.OwnArrowDeadzoneAccuracyFactor);

                if (moveMeters < deadzoneMeters)
                {
                    effectiveLat = existing.Latitude;
                    effectiveLon = existing.Longitude;
                }
            }
        }

        // Congelamiento de rumbo: solo actualiza rumbo GNSS si vel >= 1.5 m/s (~5.4 km/h)
        if (courseDegrees.HasValue && !double.IsNaN(courseDegrees.Value) &&
            speed >= ItdlConstants.OwnHeadingFreezeSpeedMps)
        {
            currentCourse = NormalizeDegrees((float)courseDegrees.Value);
        }

        OwnPositionVisualState visualState = _bftService.CurrentVisualState;
        string ownAccent = ResolveOwnAccentHex(visualState);
        string dimName = ResolveDimensionFromRole(role);
        float altitudeFt = altitudeMeters.HasValue ? (float)(altitudeMeters.Value * 3.28084) : 0f;
        float speedKnots = speedMps.HasValue ? (float)(speedMps.Value * 1.94384) : 0f;
        string sourceDesc = isExternalHarris ? "Posición propia (GPS Externo Harris)" : "Posición propia (GPS Interno)";

        var item = new CopTrackItem(
            idHex,
            string.IsNullOrWhiteSpace(callSign) ? "MI POSICIÓN" : callSign.Trim(),
            "AMIGO",
            "UNIDADPROPIA",
            dimName,
            effectiveLat,
            effectiveLon,
            altitudeFt,
            currentCourse,
            speedKnots,
            Mmsi: 0,
            Mod1: 0,
            Mod2: 0,
            Mod3: 0,
            sourceDesc,
            ownAccent,
            IsFriendly: true,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsOwnUnit: true,
            OwnVisualState: visualState);

        _tracksById[idHex] = item;
        RefreshUiCollections();
        TracksChanged?.Invoke();

        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
        {
            ShowTrackCard(item, keepTrailState: true);
        }
    }

    public void UpdateOwnHeading(float headingDegrees)
    {
        string? ownId = _ownTrackIdHex;
        if (string.IsNullOrWhiteSpace(ownId) || !_tracksById.TryGetValue(ownId, out var existing))
            return;

        float normalized = NormalizeDegrees(headingDegrees);
        _tracksById[ownId] = existing with { Course = normalized };
        TracksChanged?.Invoke();
    }

    public void AppendOwnTrailPoint(double latitude, double longitude)
    {
        lock (_ownTrailSync)
        {
            if (_ownTrailPoints.Count > 0)
            {
                var last = _ownTrailPoints[^1];
                if (Math.Abs(last.Lat - latitude) < 1e-6 && Math.Abs(last.Lon - longitude) < 1e-6)
                    return;
            }

            _ownTrailPoints.Add((longitude, latitude));
        }

        PublishOwnTrail();
    }

    [RelayCommand]
    private void CenterOnOwnPosition()
    {
        if (!string.IsNullOrWhiteSpace(_ownTrackIdHex) &&
            _tracksById.TryGetValue(_ownTrackIdHex, out var own))
        {
            CenterOnCoordinatesRequested?.Invoke(own.Latitude, own.Longitude);
        }
    }

    [RelayCommand]
    private async Task CreateQuickPoiAtOwnPositionAsync()
    {
        await _catalogService.InitializeAsync().ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(_ownTrackIdHex) ||
            !_tracksById.TryGetValue(_ownTrackIdHex, out CopTrackItem? ownTrack))
        {
            ShowTxFeedback("✕ Sin posición GPS propia disponible para marcar POI.", isError: true);
            return;
        }

        if (!_catalogService.TryComputeHash(
                TacticalCatalogType.ClassPoi,
                ItdlConstants.QuickPoiDefaultClass,
                out _,
                out byte[] classHash,
                out _,
                out _) ||
            !_catalogService.TryValidatePoiCatalogs(classHash, out _))
        {
            IReadOnlyList<TacticalCatalogItem> poiClasses = _catalogService.GetItems(TacticalCatalogType.ClassPoi);
            if (poiClasses.Count == 0)
            {
                ShowTxFeedback("✕ Catálogo class_POI no disponible en catalogs.db.", isError: true);
                return;
            }

            classHash = poiClasses[0].HashBytes;
        }

        byte[] sourceHash = _catalogService.TryComputeHash(
            TacticalCatalogType.FuentePoiAoi,
            "MANUAL",
            out _,
            out byte[] manualHash,
            out _,
            out _)
            ? manualHash
            : _catalogService.GetItdlSourceHash();

        string rawDistintivo = !string.IsNullOrWhiteSpace(_itdlController.LocalNameCpa)
            ? _itdlController.LocalNameCpa.Trim()
            : ownTrack.CallSign.Trim();

        if (string.IsNullOrWhiteSpace(rawDistintivo) ||
            string.Equals(rawDistintivo, "MI POSICIÓN", StringComparison.OrdinalIgnoreCase))
        {
            rawDistintivo = "SIMEDT";
        }

        string cleanDistintivo = new string(
            rawDistintivo
                .ToUpperInvariant()
                .Select(c => char.IsWhiteSpace(c) ? '_' : c)
                .ToArray());

        string utcStamp = DateTime.UtcNow.ToString("yyMMdd_HHmmss", CultureInfo.InvariantCulture);
        int maxPrefixLen = ItdlConstants.MaxPoiNameLength - (1 + utcStamp.Length); // 50 - 14 = 36
        string prefix = cleanDistintivo.Length > maxPrefixLen
            ? cleanDistintivo[..maxPrefixLen]
            : cleanDistintivo;
        string poiName = $"{prefix}_{utcStamp}";

        float altitudeMeters = MathF.Round(ownTrack.Altitude / 3.28084f, 1);
        byte[] idBytes = TacticalIdGenerator.GenerateManualId(_itdlController.LocalNameCpa);

        var poi = new PointOfInterest
        {
            IdTactico = ByteString.CopyFrom(idBytes),
            PoiName = poiName,
            PoiLatitude = (float)ownTrack.Latitude,
            PoiLongitude = (float)ownTrack.Longitude,
            PoiAltitude = altitudeMeters,
            PoiSource = ByteString.CopyFrom(sourceHash),
            PoiClass = ByteString.CopyFrom(classHash),
            PoiDescription = $"POI rápido en MI POSICIÓN ({utcStamp} UTC)"
        };

        if (_itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            poi.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        // Candado OPSEC #4: solo crear y guardar localmente (sin TX automático ni pantalla de edición)
        bool saved = await RegisterManualPoiAsync(poi).ConfigureAwait(false);
        if (!saved)
        {
            ShowTxFeedback("✕ No se pudo guardar el POI rápido en base local.", isError: true);
            return;
        }

        ShowTxFeedback($"✓ POI '{poiName}' guardado localmente ({ItdlConstants.QuickPoiDefaultClass}).", isError: false);
    }

    private void OnBftStateChanged()
    {
        string? ownId = _ownTrackIdHex;
        if (string.IsNullOrWhiteSpace(ownId) || !_tracksById.TryGetValue(ownId, out var existing))
            return;

        OwnPositionVisualState visualState = _bftService.CurrentVisualState;
        string accentHex = ResolveOwnAccentHex(visualState);
        bool visualChanged = existing.OwnVisualState != visualState ||
                             !string.Equals(existing.AccentHex, accentHex, StringComparison.OrdinalIgnoreCase);

        CopTrackItem current = existing;
        if (visualChanged)
        {
            current = existing with
            {
                OwnVisualState = visualState,
                AccentHex = accentHex
            };

            _tracksById[ownId] = current;
            RefreshUiCollections();
            TracksChanged?.Invoke();
        }

        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
            string.Equals(sel.IdTacticoHex, ownId, StringComparison.OrdinalIgnoreCase))
        {
            ShowTrackCard(current, keepTrailState: true);
        }
    }

    // ==================== REGISTRO MANUAL Y HARRIS NMEA ====================

    public async Task<bool> RegisterManualTrackAsync(TacticalTrack track)
    {
        if (track is null || track.IdTactico.IsEmpty)
            return false;

        if (!_catalogService.TryValidateTrackCatalogs(
                track.DimBatTrack.Span,
                track.IdentityTrack.Span,
                track.ClassTrack.Span,
                out var resolved) || resolved is null)
        {
            return false;
        }

        if (TacticalEditPolicy.IsLockedTrackClass(resolved.TrackClass.Descripcion))
            return false;

        if (track.IdTacticoRemitente.IsEmpty && _itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            track.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        string idHex = Convert.ToHexString(track.IdTactico.Span);
        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion);

        string senderName = ResolveAuthorName(
            track.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var item = new CopTrackItem(
            idHex,
            track.CallSignTrack ?? string.Empty,
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion,
            resolved.DimBat.Descripcion,
            track.LatTrack,
            track.LonTrack,
            track.AltitudTrack,
            track.CursoTrack,
            track.VelTrack,
            track.Mmsi,
            track.Mod1Track,
            track.Mod2Track,
            track.Mod3Track,
            track.DescTrack ?? string.Empty,
            accentHex,
            isFriendly,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        await _missionDb.SaveManualTrackAsync(track, _itdlController.LocalActiveIp).ConfigureAwait(false);

        _tracksById[idHex] = item;
        RefreshUiCollections();
        TracksChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(item.Latitude, item.Longitude);

        _logService.Log("MANUAL", $"Traza creada localmente ({resolved.Identity.Descripcion} / {resolved.DimBat.Descripcion})");
        return true;
    }

    public async Task<bool> RegisterManualPoiAsync(PointOfInterest poi)
    {
        if (poi is null || poi.IdTactico.IsEmpty)
            return false;

        if (!_catalogService.TryValidatePoiCatalogs(poi.PoiClass.Span, out var poiClass) || poiClass is null)
            return false;

        if (poi.IdTacticoRemitente.IsEmpty && _itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            poi.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        string idHex = Convert.ToHexString(poi.IdTactico.Span);
        var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);

        string senderName = ResolveAuthorName(
            poi.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var item = new CopPoiItem(
            idHex,
            poi.PoiName ?? string.Empty,
            poiClass.Descripcion,
            poi.PoiLatitude,
            poi.PoiLongitude,
            poi.PoiAltitude,
            poi.PoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        await _missionDb.UpsertPoiAsync(
            poi,
            _itdlController.LocalActiveIp ?? string.Empty,
            isManual: true,
            isTransmitted: false).ConfigureAwait(false);

        _poisById[idHex] = item;
        RefreshUiCollections();
        PoisChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(item.Latitude, item.Longitude);

        _logService.Log("MANUAL", $"POI creado localmente ({poiClass.Descripcion})");
        return true;
    }

    public async Task<bool> RegisterManualAoiAsync(AreaOfInterest aoi)
    {
        if (aoi is null || aoi.IdTactico.IsEmpty)
            return false;

        if (!_catalogService.TryValidateAoiCatalogs(
                aoi.AoiClass.Span,
                aoi.AoiAreaType.Span,
                out var aoiClass,
                out var aoiType) || aoiClass is null || aoiType is null)
        {
            return false;
        }

        if (aoi.IdTacticoRemitente.IsEmpty && _itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            aoi.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        byte[] wkbBytes = aoi.AoiCoordPoligon.ToByteArray();
        DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(wkbBytes, aoiType.Descripcion, aoi.Radius);
        if (decoded is null)
            return false;

        string idHex = Convert.ToHexString(aoi.IdTactico.Span);
        var (_, _, accentHex) = TacticalSymbologyFactory.ResolveAoiColors(aoiClass.Descripcion);

        string senderName = ResolveAuthorName(
            aoi.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var item = new CopAoiItem(
            idHex,
            aoiClass.Descripcion,
            aoiType.Descripcion,
            aoi.AoiPoints,
            aoi.AoiMinAlt,
            aoi.AoiMaxAlt,
            aoi.Radius,
            wkbBytes,
            decoded.CenterLatitude,
            decoded.CenterLongitude,
            aoi.AoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        await _missionDb.UpsertAoiAsync(
            aoi,
            _itdlController.LocalActiveIp ?? string.Empty,
            isManual: true,
            isTransmitted: false).ConfigureAwait(false);

        _aoisById[idHex] = item;
        RefreshUiCollections();
        AoisChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(item.CenterLatitude, item.CenterLongitude);

        _logService.Log("MANUAL", $"AOI creada localmente ({aoiClass.Descripcion} / {aoiType.Descripcion})");
        return true;
    }

    // ==================== EDICIÓN / UPSERT TÁCTICO EN CAMPO (FASE 6) ====================

    public async Task<bool> UpdateEditableTrackAsync(TacticalTrack track)
    {
        if (track is null || track.IdTactico.Length != ItdlConstants.KeySizeBytes)
            return false;

        string idHex = Convert.ToHexString(track.IdTactico.Span);

        // Doble barrera doctrinal: bloquear IsOwnUnit, Mapa 3 (Plan CSV) y clase UNIDADPROPIA
        if (IsOwnTrackId(idHex) || IsTrackInPlanRegistry(idHex))
            return false;

        if (!_tracksById.TryGetValue(idHex, out CopTrackItem? existing) || !CanEditTrack(existing))
            return false;

        if (!_catalogService.TryValidateTrackCatalogs(
                track.DimBatTrack.Span,
                track.IdentityTrack.Span,
                track.ClassTrack.Span,
                out var resolved) || resolved is null)
        {
            return false;
        }

        if (TacticalEditPolicy.IsLockedTrackClass(resolved.TrackClass.Descripcion))
            return false;

        // Preservar metadatos no expuestos en el formulario si existían en la traza original
        TrackHistoryEntity? existingEntity = await _missionDb.GetLatestTrackByIdAsync(idHex).ConfigureAwait(false);
        if (existingEntity is { IsLocal: true })
            return false;

        if (existingEntity is not null && track.CatEuroCtl == 0 && existingEntity.CatEuroCtl != 0)
        {
            track.CatEuroCtl = existingEntity.CatEuroCtl;
        }

        if (_itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            track.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        bool persisted = await _missionDb.UpsertEditableTrackAsync(track, _itdlController.LocalActiveIp).ConfigureAwait(false);
        if (!persisted)
            return false;

        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion);

        string senderName = ResolveAuthorName(
            track.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var updated = new CopTrackItem(
            idHex,
            track.CallSignTrack ?? string.Empty,
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion,
            resolved.DimBat.Descripcion,
            track.LatTrack,
            track.LonTrack,
            track.AltitudTrack,
            track.CursoTrack,
            track.VelTrack,
            track.Mmsi,
            track.Mod1Track,
            track.Mod2Track,
            track.Mod3Track,
            track.DescTrack ?? string.Empty,
            accentHex,
            isFriendly,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _tracksById[idHex] = updated;
        RefreshUiCollections();
        TracksChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(updated.Latitude, updated.Longitude);
        ShowTrackCard(updated);

        _logService.Log("EDIT", $"Traza '{updated.DisplayTitle}' actualizada en local ({resolved.Identity.Descripcion} / {resolved.DimBat.Descripcion}) — lista para TX ITDL");
        ShowTxFeedback($"✓ Traza '{updated.DisplayTitle}' actualizada en local. Usa TX ITDL para retransmitir.", isError: false);
        return true;
    }

    public async Task<bool> UpdateEditablePoiAsync(PointOfInterest poi)
    {
        if (poi is null || poi.IdTactico.Length != ItdlConstants.KeySizeBytes)
            return false;

        string idHex = Convert.ToHexString(poi.IdTactico.Span);
        if (!_poisById.ContainsKey(idHex))
            return false;

        if (!_catalogService.TryValidatePoiCatalogs(poi.PoiClass.Span, out var poiClass) || poiClass is null)
            return false;

        if (_itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            poi.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        await _missionDb.UpsertPoiAsync(
            poi,
            _itdlController.LocalActiveIp ?? string.Empty,
            isManual: true,
            isTransmitted: false).ConfigureAwait(false);

        var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);
        string senderName = ResolveAuthorName(
            poi.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var updated = new CopPoiItem(
            idHex,
            poi.PoiName ?? string.Empty,
            poiClass.Descripcion,
            poi.PoiLatitude,
            poi.PoiLongitude,
            poi.PoiAltitude,
            poi.PoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _poisById[idHex] = updated;
        RefreshUiCollections();
        PoisChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(updated.Latitude, updated.Longitude);
        ShowPoiCard(updated);

        _logService.Log("EDIT", $"POI '{updated.DisplayTitle}' actualizado en local ({poiClass.Descripcion}) — listo para TX ITDL");
        ShowTxFeedback($"✓ POI '{updated.DisplayTitle}' actualizado en local. Usa TX ITDL para retransmitir.", isError: false);
        return true;
    }

    public async Task<bool> UpdateEditableAoiAsync(AreaOfInterest aoi)
    {
        if (aoi is null || aoi.IdTactico.Length != ItdlConstants.KeySizeBytes)
            return false;

        string idHex = Convert.ToHexString(aoi.IdTactico.Span);
        if (!_aoisById.TryGetValue(idHex, out CopAoiItem? existing) || !CanEditAoi(existing))
            return false;

        if (!_catalogService.TryValidateAoiCatalogs(
                aoi.AoiClass.Span,
                aoi.AoiAreaType.Span,
                out var aoiClass,
                out var aoiType) || aoiClass is null || aoiType is null)
        {
            return false;
        }

        // Doble barrera: solo CÍRCULO, POLÍGONO o POLILÍNEA y sin cambiar el tipo geométrico original
        if (!TacticalEditPolicy.TryResolveEditableAoiShape(existing.AreaTypeName, out AoiShapeKind existingShape) ||
            !TacticalEditPolicy.TryResolveEditableAoiShape(aoiType.Descripcion, out AoiShapeKind nextShape) ||
            existingShape != nextShape)
        {
            return false;
        }

        byte[] wkbBytes = aoi.AoiCoordPoligon.ToByteArray();
        DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(wkbBytes, aoiType.Descripcion, aoi.Radius);
        if (decoded is null)
            return false;

        if (_itdlController.LocalIdTactico is { Length: > 0 } localId)
        {
            aoi.IdTacticoRemitente = ByteString.CopyFrom(localId);
        }

        await _missionDb.UpsertAoiAsync(
            aoi,
            _itdlController.LocalActiveIp ?? string.Empty,
            isManual: true,
            isTransmitted: false).ConfigureAwait(false);

        var (_, _, accentHex) = TacticalSymbologyFactory.ResolveAoiColors(aoiClass.Descripcion);
        string senderName = ResolveAuthorName(
            aoi.IdTacticoRemitente.Span,
            _itdlController.LocalActiveIp,
            isManual: true,
            isOwnUnit: false);

        var updated = new CopAoiItem(
            idHex,
            aoiClass.Descripcion,
            aoiType.Descripcion,
            aoi.AoiPoints,
            aoi.AoiMinAlt,
            aoi.AoiMaxAlt,
            aoi.Radius,
            wkbBytes,
            decoded.CenterLatitude,
            decoded.CenterLongitude,
            aoi.AoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: true,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _aoisById[idHex] = updated;
        RefreshUiCollections();
        AoisChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(updated.CenterLatitude, updated.CenterLongitude);
        ShowAoiCard(updated);

        _logService.Log("EDIT", $"AOI '{updated.DisplayTitle}' ({aoiType.Descripcion}) actualizada en local — lista para TX ITDL");
        ShowTxFeedback($"✓ AOI '{updated.DisplayTitle}' actualizada en local. Usa TX ITDL para retransmitir.", isError: false);
        return true;
    }

    public void RegisterHarrisTrack(TacticalNode node, HarrisNmeaFix fix)
    {
        if (node is null || fix is null || node.IdTactico is not { Length: > 0 })
            return;

        string dimName = ResolveDimensionFromRole(node.Role);
        const string identityName = "AMIGO";
        const string className = "UNIDADPROPIA";

        if (!_catalogService.TryComputeHash(TacticalCatalogType.DimencionBatalla, dimName, out _, out byte[] dimHash, out _, out _) ||
            !_catalogService.TryComputeHash(TacticalCatalogType.TrackIdentity, identityName, out _, out byte[] idHash, out _, out _) ||
            !_catalogService.TryComputeHash(TacticalCatalogType.ClassTrack, className, out _, out byte[] classHash, out _, out _))
        {
            return;
        }

        byte[] sourceHash = _catalogService.TryComputeHash(TacticalCatalogType.FuenteTrack, "HARRIS", out _, out byte[] harrisHash, out _, out _)
            ? harrisHash
            : _catalogService.GetItdlSourceHash();

        string idHex = Convert.ToHexString(node.IdTactico);
        float altitudeFt = fix.AltitudeMeters.HasValue ? (float)(fix.AltitudeMeters.Value * 3.28084) : 0f;
        float speedKnots = fix.SpeedKnots.HasValue ? (float)fix.SpeedKnots.Value : 0f;
        float courseDeg = fix.CourseDegrees.HasValue ? (float)fix.CourseDegrees.Value : 0f;
        string description = $"Harris NMEA ({fix.SentenceType}) · Rol: {node.Role}";

        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(identityName, className);

        var item = new CopTrackItem(
            idHex,
            node.NameCpa,
            identityName,
            className,
            dimName,
            fix.Latitude,
            fix.Longitude,
            altitudeFt,
            courseDeg,
            speedKnots,
            Mmsi: 0,
            Mod1: 0,
            Mod2: 0,
            Mod3: 0,
            description,
            accentHex,
            isFriendly,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            new DateTimeOffset(fix.UtcTimestamp).ToUnixTimeMilliseconds(),
            SenderName: node.NameCpa);

        var protoTrack = new TacticalTrack
        {
            IdTactico = ByteString.CopyFrom(node.IdTactico),
            Mmsi = 0,
            TgtRepDesc = ByteString.CopyFrom(sourceHash),
            CatEuroCtl = 0,
            ClassTrack = ByteString.CopyFrom(classHash),
            IdentityTrack = ByteString.CopyFrom(idHash),
            DimBatTrack = ByteString.CopyFrom(dimHash),
            LatTrack = (float)fix.Latitude,
            LonTrack = (float)fix.Longitude,
            AltitudTrack = altitudeFt,
            CursoTrack = courseDeg,
            VelTrack = speedKnots,
            CallSignTrack = node.NameCpa,
            DescTrack = description
        };

        _tracksById[idHex] = item;
        _ = _missionDb.SaveRemoteTrackIfDueAsync(protoTrack, fix.SenderIp);

        RefreshUiCollections();
        TracksChanged?.Invoke();

        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
        {
            ShowTrackCard(item, keepTrailState: true);
        }
    }

    // ==================== CARGA / LIMPIEZA DE SESIÓN ====================

    public async Task LoadFromMissionDbAsync()
    {
        await _catalogService.InitializeAsync().ConfigureAwait(false);

        _tracksById.Clear();
        _poisById.Clear();
        _aoisById.Clear();

        IReadOnlyList<TrackHistoryEntity> savedTracks = await _missionDb.GetLatestTracksAsync().ConfigureAwait(false);
        foreach (var entity in savedTracks)
        {
            if (entity.IsLocal)
                continue;

            if (!_catalogService.TryValidateTrackCatalogs(
                    entity.DimBatTrack,
                    entity.IdentityTrack,
                    entity.ClassTrack,
                    out var resolved) || resolved is null)
            {
                continue;
            }

            var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
                resolved.Identity.Descripcion,
                resolved.TrackClass.Descripcion);

            string author = ResolveAuthorName(
                entity.IdTacticoRemisor,
                entity.SenderIp,
                entity.IsManual,
                isOwnUnit: false);

            _tracksById[entity.IdTacticoHex] = new CopTrackItem(
                entity.IdTacticoHex,
                entity.CallSignTrack,
                resolved.Identity.Descripcion,
                resolved.TrackClass.Descripcion,
                resolved.DimBat.Descripcion,
                entity.LatTrack,
                entity.LonTrack,
                entity.AltitudTrack,
                entity.CursoTrack,
                entity.VelTrack,
                entity.Mmsi,
                entity.Mod1Track,
                entity.Mod2Track,
                entity.Mod3Track,
                entity.DescTrack,
                accentHex,
                isFriendly,
                IsRestored: true,
                IsManual: entity.IsManual,
                IsTransmitted: entity.IsTransmitted,
                entity.ReceivedUtcMs,
                SenderName: author);
        }

        IReadOnlyList<PoiEntity> savedPois = await _missionDb.GetAllPoisAsync().ConfigureAwait(false);
        foreach (var entity in savedPois)
        {
            if (!_catalogService.TryValidatePoiCatalogs(entity.PoiClass, out var poiClass) || poiClass is null)
                continue;

            var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);

            string author = ResolveAuthorName(
                entity.IdTacticoRemisor,
                entity.SenderIp,
                entity.IsManual,
                isOwnUnit: false);

            _poisById[entity.IdTacticoHex] = new CopPoiItem(
                entity.IdTacticoHex,
                entity.PoiName,
                poiClass.Descripcion,
                entity.PoiLatitude,
                entity.PoiLongitude,
                entity.PoiAltitude,
                entity.PoiDescription,
                accentHex,
                IsRestored: true,
                IsManual: entity.IsManual,
                IsTransmitted: entity.IsTransmitted,
                entity.UpdatedUtcMs,
                SenderName: author);
        }

        IReadOnlyList<AoiEntity> savedAois = await _missionDb.GetAllAoisAsync().ConfigureAwait(false);
        foreach (var entity in savedAois)
        {
            if (!_catalogService.TryValidateAoiCatalogs(
                    entity.AoiClass,
                    entity.AoiAreaType,
                    out var aoiClass,
                    out var aoiType) || aoiClass is null || aoiType is null)
            {
                continue;
            }

            DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(
                entity.AoiCoordPoligon,
                aoiType.Descripcion,
                entity.Radius);

            if (decoded is null)
                continue;

            var (_, _, accentHex) = TacticalSymbologyFactory.ResolveAoiColors(aoiClass.Descripcion);

            string author = ResolveAuthorName(
                entity.IdTacticoRemisor,
                entity.SenderIp,
                entity.IsManual,
                isOwnUnit: false);

            _aoisById[entity.IdTacticoHex] = new CopAoiItem(
                entity.IdTacticoHex,
                aoiClass.Descripcion,
                aoiType.Descripcion,
                entity.AoiPoints,
                entity.AoiMinAlt,
                entity.AoiMaxAlt,
                entity.Radius,
                entity.AoiCoordPoligon,
                decoded.CenterLatitude,
                decoded.CenterLongitude,
                entity.AoiDescription,
                accentHex,
                IsRestored: true,
                IsManual: entity.IsManual,
                IsTransmitted: entity.IsTransmitted,
                entity.UpdatedUtcMs,
                SenderName: author);
        }

        IReadOnlyList<TrackHistoryEntity> ownHistory = await _missionDb.GetOwnRouteTrailAsync().ConfigureAwait(false);
        lock (_ownTrailSync)
        {
            _ownTrailPoints.Clear();
            foreach (var pt in ownHistory)
            {
                _ownTrailPoints.Add((pt.LonTrack, pt.LatTrack));
            }
        }

        if (ownHistory.Count > 0)
        {
            var lastOwn = ownHistory[^1];
            _ownTrackIdHex = lastOwn.IdTacticoHex;
            OwnPositionVisualState visualState = _bftService.CurrentVisualState;

            _tracksById[lastOwn.IdTacticoHex] = new CopTrackItem(
                lastOwn.IdTacticoHex,
                string.IsNullOrWhiteSpace(lastOwn.CallSignTrack) ? "MI POSICIÓN" : lastOwn.CallSignTrack,
                "AMIGO",
                "UNIDADPROPIA",
                "TIERRA",
                lastOwn.LatTrack,
                lastOwn.LonTrack,
                lastOwn.AltitudTrack,
                lastOwn.CursoTrack,
                lastOwn.VelTrack,
                Mmsi: 0,
                Mod1: 0,
                Mod2: 0,
                Mod3: 0,
                "Última posición propia restaurada de misión",
                ResolveOwnAccentHex(visualState),
                IsFriendly: true,
                IsRestored: true,
                IsManual: false,
                IsTransmitted: false,
                lastOwn.ReceivedUtcMs,
                IsOwnUnit: true,
                OwnVisualState: visualState);
        }

        PublishOwnTrail();
        RefreshUiCollections();
        TracksChanged?.Invoke();
        PoisChanged?.Invoke();
        AoisChanged?.Invoke();

        if (_tracksById.Count > 0 || _poisById.Count > 0 || _aoisById.Count > 0)
        {
            _logService.Log(
                "COP",
                $"COP restaurada: {_tracksById.Count} trazas, {_poisById.Count} POIs, {_aoisById.Count} AOIs");
        }
    }

    public void ClearSessionState()
    {
        _tracksById.Clear();
        _poisById.Clear();
        _aoisById.Clear();

        lock (_ownTrailSync)
        {
            _ownTrailPoints.Clear();
        }
        _ownTrackIdHex = null;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Tracks.Clear();
            Pois.Clear();
            Aois.Clear();
            SelectedObject = null;
            IsSummaryPanelOpen = false;
            IsRadialMenuOpen = false;
            IsActiveTrailVisible = false;
            HasTxFeedback = false;
            CopSummaryText = "COP: 0T · 0P · 0A";
        });

        PublishOwnTrail();
        ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
        TracksChanged?.Invoke();
        PoisChanged?.Invoke();
        AoisChanged?.Invoke();
    }

    // ==================== MENÚ RADIAL TIPO ATAK Y SELECCIÓN ====================

    public bool OpenRadialMenuFromMap(TacticalObjectKind kind, string idTacticoHex)
    {
        if (string.IsNullOrWhiteSpace(idTacticoHex))
            return false;

        string title;
        string subtitle;
        string badge;
        string txText;

        switch (kind)
        {
            case TacticalObjectKind.Track when _tracksById.TryGetValue(idTacticoHex, out var trackItem):
                title = trackItem.DisplayTitle;
                subtitle = trackItem.Subtitle;
                badge = trackItem.SourceBadge;
                txText = trackItem.IsOwnUnit
                    ? (!_bftService.CanUseBft ? "BFT BLOQ" : (_bftService.IsBftEnabled ? "BFT OFF" : "BFT ON"))
                    : (trackItem.IsTransmitted ? "REENVIAR" : "TX ITDL");
                break;

            case TacticalObjectKind.Poi when _poisById.TryGetValue(idTacticoHex, out var poiItem):
                title = poiItem.DisplayTitle;
                subtitle = $"POI · {poiItem.ClassName}";
                badge = poiItem.SourceBadge;
                txText = poiItem.IsTransmitted ? "REENVIAR" : "TX ITDL";
                break;

            case TacticalObjectKind.Aoi when _aoisById.TryGetValue(idTacticoHex, out var aoiItem):
                title = aoiItem.DisplayTitle;
                subtitle = $"AOI · {aoiItem.AreaTypeName}";
                badge = aoiItem.SourceBadge;
                txText = aoiItem.IsTransmitted ? "REENVIAR" : "TX ITDL";
                break;

            default:
                return false;
        }

        _radialTargetKind = kind;
        _radialTargetIdHex = idTacticoHex;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            SelectedObject = null;
            IsSummaryPanelOpen = false;
            RadialMenuTitle = title;
            RadialMenuSubtitle = subtitle;
            RadialMenuSourceBadge = badge;
            RadialMenuTransmitText = txText;
            IsRadialMenuOpen = true;
        });

        return true;
    }

    public void SelectFeatureFromMap(TacticalObjectKind kind, string idTacticoHex)
    {
        if (string.IsNullOrWhiteSpace(idTacticoHex))
            return;

        switch (kind)
        {
            case TacticalObjectKind.Track when _tracksById.TryGetValue(idTacticoHex, out var track):
                ShowTrackCard(track);
                break;

            case TacticalObjectKind.Poi when _poisById.TryGetValue(idTacticoHex, out var poi):
                ShowPoiCard(poi);
                break;

            case TacticalObjectKind.Aoi when _aoisById.TryGetValue(idTacticoHex, out var aoi):
                ShowAoiCard(aoi);
                break;
        }
    }

    [RelayCommand]
    private void CloseRadialMenu()
    {
        IsRadialMenuOpen = false;
    }

    [RelayCommand]
    private void OpenDetailsFromRadial()
    {
        TacticalObjectKind kind = _radialTargetKind;
        string idHex = _radialTargetIdHex;
        IsRadialMenuOpen = false;
        SelectFeatureFromMap(kind, idHex);
    }

    [RelayCommand]
    private async Task TransmitFromRadialAsync()
    {
        TacticalObjectKind kind = _radialTargetKind;
        string idHex = _radialTargetIdHex;
        IsRadialMenuOpen = false;

        if (kind == TacticalObjectKind.Track && IsOwnTrackId(idHex))
        {
            BftToggleResult res = _bftService.ToggleBft();
            ShowTxFeedback(res.Message, isError: !res.Success);
            return;
        }

        await TransmitObjectByIdAsync(kind, idHex);
    }

    [RelayCommand]
    private async Task TransmitSelectedObjectAsync()
    {
        if (SelectedObject is not { } current)
            return;

        if (current.Kind == TacticalObjectKind.Track && IsOwnTrackId(current.IdTacticoHex))
        {
            BftToggleResult res = _bftService.ToggleBft();
            ShowTxFeedback(res.Message, isError: !res.Success);
            return;
        }

        await TransmitObjectByIdAsync(current.Kind, current.IdTacticoHex);
    }

    [RelayCommand]
    private async Task ConfirmSelectedObjectRxAsync()
    {
        if (SelectedObject is not { CanConfirmRx: true } current)
            return;

        string ackText = $"CONFIRMO RX: {current.Title}";
        bool sent = await _itdlController.SendChatAsync(ackText).ConfigureAwait(false);
        ShowTxFeedback(
            sent ? $"✓ {ackText}" : "✕ No enviado: enlace ITDL inactivo.",
            isError: !sent);
    }

    [RelayCommand]
    private void EditSelectedObject()
    {
        if (SelectedObject is not { CanEdit: true } current)
            return;

        RequestEditById(current.Kind, current.IdTacticoHex);
    }

    private void RequestEditById(TacticalObjectKind kind, string idHex)
    {
        if (string.IsNullOrWhiteSpace(idHex))
            return;

        switch (kind)
        {
            case TacticalObjectKind.Track:
                if (!_tracksById.TryGetValue(idHex, out CopTrackItem? track) || !CanEditTrack(track))
                {
                    ShowTxFeedback("✕ Traza bloqueada contra edición (unidad propia / Plan CSV).", isError: true);
                    return;
                }

                IsSummaryPanelOpen = false;
                IsRadialMenuOpen = false;
                SelectedObject = null;
                EditTrackRequested?.Invoke(track);
                break;

            case TacticalObjectKind.Poi:
                if (!_poisById.TryGetValue(idHex, out CopPoiItem? poi))
                    return;

                IsSummaryPanelOpen = false;
                IsRadialMenuOpen = false;
                SelectedObject = null;
                EditPoiRequested?.Invoke(poi);
                break;

            case TacticalObjectKind.Aoi:
                if (!_aoisById.TryGetValue(idHex, out CopAoiItem? aoi) || !CanEditAoi(aoi))
                {
                    ShowTxFeedback("✕ Solo las AOIs CÍRCULO, POLÍGONO y POLILÍNEA son editables.", isError: true);
                    return;
                }

                IsSummaryPanelOpen = false;
                IsRadialMenuOpen = false;
                SelectedObject = null;
                EditAoiRequested?.Invoke(aoi);
                break;
        }
    }

    // ==================== COMANDOS DEL RESUMEN COP Y BOTÓN ⋮ ====================

    [RelayCommand]
    private void ToggleSummaryPanel()
    {
        IsSummaryPanelOpen = !IsSummaryPanelOpen;
        if (IsSummaryPanelOpen)
            IsRadialMenuOpen = false;
    }

    [RelayCommand]
    private void CloseSummaryPanel() => IsSummaryPanelOpen = false;

    [RelayCommand]
    private void SelectSummaryTab(string? tabName)
    {
        if (Enum.TryParse<CopSummaryTab>(tabName, ignoreCase: true, out var target))
            ActiveSummaryTab = target;
    }

    [RelayCommand]
    private void FocusTrack(CopTrackItem? track)
    {
        if (track is null)
            return;

        IsSummaryPanelOpen = false;
        IsRadialMenuOpen = false;
        ShowTrackCard(track);
        CenterOnCoordinatesRequested?.Invoke(track.Latitude, track.Longitude);
    }

    [RelayCommand]
    private void FocusPoi(CopPoiItem? poi)
    {
        if (poi is null)
            return;

        IsSummaryPanelOpen = false;
        IsRadialMenuOpen = false;
        ShowPoiCard(poi);
        CenterOnCoordinatesRequested?.Invoke(poi.Latitude, poi.Longitude);
    }

    [RelayCommand]
    private void FocusAoi(CopAoiItem? aoi)
    {
        if (aoi is null)
            return;

        IsSummaryPanelOpen = false;
        IsRadialMenuOpen = false;
        ShowAoiCard(aoi);
        CenterOnCoordinatesRequested?.Invoke(aoi.CenterLatitude, aoi.CenterLongitude);
    }

    [RelayCommand]
    private async Task OpenTrackActionsAsync(CopTrackItem? track)
    {
        if (track is null)
            return;

        if (track.IsOwnUnit)
        {
            string bftOpt = !_bftService.CanUseBft
                ? "BFT bloqueado (GPS Externo Harris)"
                : (_bftService.IsBftEnabled ? "Detener BFT (Silencio TX)" : "Activar BFT (TX Posición)");

            string? choice = await _navigationService.ShowActionSheetAsync(
                track.DisplayTitle,
                "Cancelar",
                bftOpt,
                "Ver detalles",
                "Centrar en mapa");

            if (choice == bftOpt)
            {
                BftToggleResult res = _bftService.ToggleBft();
                ShowTxFeedback(res.Message, isError: !res.Success);
            }
            else if (choice == "Ver detalles")
            {
                IsSummaryPanelOpen = false;
                ShowTrackCard(track);
            }
            else if (choice == "Centrar en mapa")
            {
                IsSummaryPanelOpen = false;
                CenterOnCoordinatesRequested?.Invoke(track.Latitude, track.Longitude);
            }
            return;
        }

        const string editOpt = "Editar objeto";
        string txOpt = track.IsTransmitted ? "Reenviar por ITDL" : "Enviar por ITDL";
        bool canEdit = CanEditTrack(track);

        string? action = canEdit
            ? await _navigationService.ShowActionSheetAsync(
                track.DisplayTitle,
                "Cancelar",
                txOpt,
                editOpt,
                "Ver detalles",
                "Centrar en mapa")
            : await _navigationService.ShowActionSheetAsync(
                track.DisplayTitle,
                "Cancelar",
                txOpt,
                "Ver detalles",
                "Centrar en mapa");

        if (action == txOpt)
        {
            await TransmitObjectByIdAsync(TacticalObjectKind.Track, track.IdTacticoHex);
        }
        else if (action == editOpt && canEdit)
        {
            RequestEditById(TacticalObjectKind.Track, track.IdTacticoHex);
        }
        else if (action == "Ver detalles")
        {
            IsSummaryPanelOpen = false;
            ShowTrackCard(track);
        }
        else if (action == "Centrar en mapa")
        {
            IsSummaryPanelOpen = false;
            CenterOnCoordinatesRequested?.Invoke(track.Latitude, track.Longitude);
        }
    }

    [RelayCommand]
    private async Task OpenPoiActionsAsync(CopPoiItem? poi)
    {
        if (poi is null)
            return;

        const string editOpt = "Editar objeto";
        string txOpt = poi.IsTransmitted ? "Reenviar por ITDL" : "Enviar por ITDL";
        string? action = await _navigationService.ShowActionSheetAsync(
            poi.DisplayTitle,
            "Cancelar",
            txOpt,
            editOpt,
            "Ver detalles",
            "Centrar en mapa");

        if (action == txOpt)
        {
            await TransmitObjectByIdAsync(TacticalObjectKind.Poi, poi.IdTacticoHex);
        }
        else if (action == editOpt)
        {
            RequestEditById(TacticalObjectKind.Poi, poi.IdTacticoHex);
        }
        else if (action == "Ver detalles")
        {
            IsSummaryPanelOpen = false;
            ShowPoiCard(poi);
        }
        else if (action == "Centrar en mapa")
        {
            IsSummaryPanelOpen = false;
            CenterOnCoordinatesRequested?.Invoke(poi.Latitude, poi.Longitude);
        }
    }

    [RelayCommand]
    private async Task OpenAoiActionsAsync(CopAoiItem? aoi)
    {
        if (aoi is null)
            return;

        const string editOpt = "Editar objeto";
        string txOpt = aoi.IsTransmitted ? "Reenviar por ITDL" : "Enviar por ITDL";
        bool canEdit = CanEditAoi(aoi);

        string? action = canEdit
            ? await _navigationService.ShowActionSheetAsync(
                aoi.DisplayTitle,
                "Cancelar",
                txOpt,
                editOpt,
                "Ver detalles",
                "Centrar en mapa")
            : await _navigationService.ShowActionSheetAsync(
                aoi.DisplayTitle,
                "Cancelar",
                txOpt,
                "Ver detalles",
                "Centrar en mapa");

        if (action == txOpt)
        {
            await TransmitObjectByIdAsync(TacticalObjectKind.Aoi, aoi.IdTacticoHex);
        }
        else if (action == editOpt && canEdit)
        {
            RequestEditById(TacticalObjectKind.Aoi, aoi.IdTacticoHex);
        }
        else if (action == "Ver detalles")
        {
            IsSummaryPanelOpen = false;
            ShowAoiCard(aoi);
        }
        else if (action == "Centrar en mapa")
        {
            IsSummaryPanelOpen = false;
            CenterOnCoordinatesRequested?.Invoke(aoi.CenterLatitude, aoi.CenterLongitude);
        }
    }

    [RelayCommand]
    private void CloseSelectionCard()
    {
        SelectedObject = null;
        IsActiveTrailVisible = false;
        ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
    }

    [RelayCommand]
    private async Task ToggleActiveTrackTrailAsync()
    {
        if (SelectedObject is not { Kind: TacticalObjectKind.Track } current)
            return;

        if (IsOwnTrackId(current.IdTacticoHex))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ShowOwnTrail = !ShowOwnTrail;
                IsActiveTrailVisible = ShowOwnTrail;
            });
            return;
        }

        if (IsActiveTrailVisible)
        {
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
            return;
        }

        IReadOnlyList<TrackHistoryEntity> history =
            await _missionDb.GetTrackTrailAsync(current.IdTacticoHex).ConfigureAwait(false);

        var coords = history
            .Select(p => ((double)p.LonTrack, (double)p.LatTrack))
            .ToArray();

        bool isFriendly = _tracksById.TryGetValue(current.IdTacticoHex, out var track) && track.IsFriendly;

        MainThread.BeginInvokeOnMainThread(() => IsActiveTrailVisible = coords.Length >= 2);
        ActiveTrailChanged?.Invoke(coords, isFriendly);
    }

    // ==================== TRANSMISIÓN ITDL DE OBJETOS ====================

    private async Task TransmitObjectByIdAsync(TacticalObjectKind kind, string idHex)
    {
        if (string.IsNullOrWhiteSpace(idHex))
            return;

        byte[] itdlSource = _catalogService.GetItdlSourceHash();

        switch (kind)
        {
            case TacticalObjectKind.Track:
                {
                    TrackHistoryEntity? entity = await _missionDb.GetLatestTrackByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("✕ Traza no encontrada en base local.", isError: true);
                        return;
                    }

                    string cs = entity.CallSignTrack ?? string.Empty;
                    string desc = entity.DescTrack ?? string.Empty;

                    var proto = new TacticalTrack
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        Mmsi = entity.Mmsi,
                        TgtRepDesc = ByteString.CopyFrom(itdlSource),
                        CatEuroCtl = entity.CatEuroCtl,
                        ClassTrack = ByteString.CopyFrom(entity.ClassTrack),
                        IdentityTrack = ByteString.CopyFrom(entity.IdentityTrack),
                        DimBatTrack = ByteString.CopyFrom(entity.DimBatTrack),
                        Mod1Track = entity.Mod1Track,
                        Mod2Track = entity.Mod2Track,
                        Mod3Track = entity.Mod3Track,
                        LatTrack = entity.LatTrack,
                        LonTrack = entity.LonTrack,
                        AltitudTrack = entity.AltitudTrack,
                        CursoTrack = entity.CursoTrack,
                        VelTrack = entity.VelTrack,
                        CallSignTrack = cs.Length > ItdlConstants.MaxTrackCallSignLength
                            ? cs[..ItdlConstants.MaxTrackCallSignLength]
                            : cs,
                        DescTrack = desc.Length > ItdlConstants.MaxTacticalDescriptionLength
                            ? desc[..ItdlConstants.MaxTacticalDescriptionLength]
                            : desc
                    };

                    if (entity.IdTacticoRemisor is { Length: > 0 })
                        proto.IdTacticoRemitente = ByteString.CopyFrom(entity.IdTacticoRemisor);

                    bool sent = await _itdlController.SendTrackAsync(proto).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("✕ No enviado: verifica enlace ITDL activo (RF / WAN).", isError: true);
                        return;
                    }

                    await _missionDb.MarkTrackTransmittedAsync(idHex).ConfigureAwait(false);
                    if (_tracksById.TryGetValue(idHex, out var existing))
                    {
                        var updated = existing with { IsTransmitted = true };
                        _tracksById[idHex] = updated;
                        RefreshUiCollections();
                        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowTrackCard(updated, keepTrailState: true);
                        }
                        ShowTxFeedback($"✓ Traza '{updated.DisplayTitle}' transmitida por ITDL.", isError: false);
                    }
                    break;
                }

            case TacticalObjectKind.Poi:
                {
                    PoiEntity? entity = await _missionDb.GetPoiByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("✕ POI no encontrado en base local.", isError: true);
                        return;
                    }

                    string name = entity.PoiName ?? string.Empty;
                    string desc = entity.PoiDescription ?? string.Empty;

                    var proto = new PointOfInterest
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        PoiName = name.Length > ItdlConstants.MaxPoiNameLength
                            ? name[..ItdlConstants.MaxPoiNameLength]
                            : name,
                        PoiLatitude = entity.PoiLatitude,
                        PoiLongitude = entity.PoiLongitude,
                        PoiAltitude = entity.PoiAltitude,
                        PoiSource = ByteString.CopyFrom(itdlSource),
                        PoiClass = ByteString.CopyFrom(entity.PoiClass),
                        PoiDescription = desc.Length > ItdlConstants.MaxTacticalDescriptionLength
                            ? desc[..ItdlConstants.MaxTacticalDescriptionLength]
                            : desc
                    };

                    if (entity.IdTacticoRemisor is { Length: > 0 })
                        proto.IdTacticoRemitente = ByteString.CopyFrom(entity.IdTacticoRemisor);

                    bool sent = await _itdlController.SendPoiAsync(proto).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("✕ No enviado: verifica enlace ITDL activo (RF / WAN).", isError: true);
                        return;
                    }

                    await _missionDb.MarkPoiTransmittedAsync(idHex).ConfigureAwait(false);
                    if (_poisById.TryGetValue(idHex, out var existing))
                    {
                        var updated = existing with { IsTransmitted = true };
                        _poisById[idHex] = updated;
                        RefreshUiCollections();
                        if (SelectedObject is { Kind: TacticalObjectKind.Poi } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowPoiCard(updated);
                        }
                        ShowTxFeedback($"✓ POI '{updated.DisplayTitle}' transmitido por ITDL.", isError: false);
                    }
                    break;
                }

            case TacticalObjectKind.Aoi:
                {
                    AoiEntity? entity = await _missionDb.GetAoiByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("✕ AOI no encontrada en base local.", isError: true);
                        return;
                    }

                    string desc = entity.AoiDescription ?? string.Empty;

                    var proto = new AreaOfInterest
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        AoiPoints = entity.AoiPoints,
                        AoiMinAlt = entity.AoiMinAlt,
                        AoiMaxAlt = entity.AoiMaxAlt,
                        AoiCoordPoligon = ByteString.CopyFrom(entity.AoiCoordPoligon),
                        Radius = entity.Radius,
                        AoiSource = ByteString.CopyFrom(itdlSource),
                        AoiClass = ByteString.CopyFrom(entity.AoiClass),
                        AoiDescription = desc.Length > ItdlConstants.MaxTacticalDescriptionLength
                            ? desc[..ItdlConstants.MaxTacticalDescriptionLength]
                            : desc,
                        AoiAreaType = ByteString.CopyFrom(entity.AoiAreaType)
                    };

                    if (entity.IdTacticoRemisor is { Length: > 0 })
                        proto.IdTacticoRemitente = ByteString.CopyFrom(entity.IdTacticoRemisor);

                    bool sent = await _itdlController.SendAoiAsync(proto).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("✕ No enviado: verifica enlace ITDL activo (RF / WAN).", isError: true);
                        return;
                    }

                    await _missionDb.MarkAoiTransmittedAsync(idHex).ConfigureAwait(false);
                    if (_aoisById.TryGetValue(idHex, out var existing))
                    {
                        var updated = existing with { IsTransmitted = true };
                        _aoisById[idHex] = updated;
                        RefreshUiCollections();
                        if (SelectedObject is { Kind: TacticalObjectKind.Aoi } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowAoiCard(updated);
                        }
                        ShowTxFeedback($"✓ AOI '{updated.DisplayTitle}' transmitida por ITDL.", isError: false);
                    }
                    break;
                }
        }
    }

    // ==================== RECEPCIÓN ITDL ====================

    private void OnTrackReceived(TacticalTrack track, string senderIp)
    {
        if (!_catalogService.TryValidateTrackCatalogs(
                track.DimBatTrack.Span,
                track.IdentityTrack.Span,
                track.ClassTrack.Span,
                out var resolved) || resolved is null)
        {
            _logService.Log("RX-ERR", "ITDL(TRK) descartado (catálogo no sincronizado)");
            return;
        }

        track.TgtRepDesc = ByteString.CopyFrom(_catalogService.GetItdlSourceHash());

        string idHex = Convert.ToHexString(track.IdTactico.Span);
        if (IsOwnTrackId(idHex))
            return;

        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion);

        string senderName = ResolveAuthorName(
            track.IdTacticoRemitente.Span,
            senderIp,
            isManual: false,
            isOwnUnit: false);

        var item = new CopTrackItem(
            idHex,
            track.CallSignTrack ?? string.Empty,
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion,
            resolved.DimBat.Descripcion,
            track.LatTrack,
            track.LonTrack,
            track.AltitudTrack,
            track.CursoTrack,
            track.VelTrack,
            track.Mmsi,
            track.Mod1Track,
            track.Mod2Track,
            track.Mod3Track,
            track.DescTrack ?? string.Empty,
            accentHex,
            isFriendly,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _tracksById[idHex] = item;
        _ = _missionDb.SaveRemoteTrackIfDueAsync(track, senderIp);

        RefreshUiCollections();
        TracksChanged?.Invoke();

        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
        {
            ShowTrackCard(item, keepTrailState: true);
        }
    }

    private void OnPoiReceived(PointOfInterest poi, string senderIp)
    {
        if (!_catalogService.TryValidatePoiCatalogs(poi.PoiClass.Span, out var poiClass) || poiClass is null)
        {
            _logService.Log("RX-ERR", "ITDL(POI) descartado (catálogo no sincronizado)");
            return;
        }

        poi.PoiSource = ByteString.CopyFrom(_catalogService.GetItdlSourceHash());

        string idHex = Convert.ToHexString(poi.IdTactico.Span);
        var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);

        string senderName = ResolveAuthorName(
            poi.IdTacticoRemitente.Span,
            senderIp,
            isManual: false,
            isOwnUnit: false);

        var item = new CopPoiItem(
            idHex,
            poi.PoiName ?? string.Empty,
            poiClass.Descripcion,
            poi.PoiLatitude,
            poi.PoiLongitude,
            poi.PoiAltitude,
            poi.PoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _poisById[idHex] = item;
        _ = _missionDb.UpsertPoiAsync(poi, senderIp, isManual: false, isTransmitted: false);

        RefreshUiCollections();
        PoisChanged?.Invoke();

        if (SelectedObject is { Kind: TacticalObjectKind.Poi } sel &&
            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
        {
            ShowPoiCard(item);
        }
    }

    private void OnAoiReceived(AreaOfInterest aoi, string senderIp)
    {
        if (!_catalogService.TryValidateAoiCatalogs(
                aoi.AoiClass.Span,
                aoi.AoiAreaType.Span,
                out var aoiClass,
                out var aoiType) || aoiClass is null || aoiType is null)
        {
            _logService.Log("RX-ERR", "ITDL(AOI) descartado (catálogo no sincronizado)");
            return;
        }

        byte[] wkbBytes = aoi.AoiCoordPoligon.ToByteArray();
        DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(wkbBytes, aoiType.Descripcion, aoi.Radius);
        if (decoded is null)
        {
            _logService.Log("RX-ERR", "ITDL(AOI) descartado (geometría WKB inválida o vacía)");
            return;
        }

        aoi.AoiSource = ByteString.CopyFrom(_catalogService.GetItdlSourceHash());

        string idHex = Convert.ToHexString(aoi.IdTactico.Span);
        var (_, _, accentHex) = TacticalSymbologyFactory.ResolveAoiColors(aoiClass.Descripcion);

        string senderName = ResolveAuthorName(
            aoi.IdTacticoRemitente.Span,
            senderIp,
            isManual: false,
            isOwnUnit: false);

        var item = new CopAoiItem(
            idHex,
            aoiClass.Descripcion,
            aoiType.Descripcion,
            aoi.AoiPoints,
            aoi.AoiMinAlt,
            aoi.AoiMaxAlt,
            aoi.Radius,
            wkbBytes,
            decoded.CenterLatitude,
            decoded.CenterLongitude,
            aoi.AoiDescription ?? string.Empty,
            accentHex,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SenderName: senderName);

        _aoisById[idHex] = item;
        _ = _missionDb.UpsertAoiAsync(aoi, senderIp, isManual: false, isTransmitted: false);

        RefreshUiCollections();
        AoisChanged?.Invoke();

        if (SelectedObject is { Kind: TacticalObjectKind.Aoi } sel &&
            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
        {
            ShowAoiCard(item);
        }
    }

    // ==================== FICHAS TÁCTICAS Y AUXILIARES ====================

    private void ShowTrackCard(CopTrackItem track, bool keepTrailState = false)
    {
        var extraParts = new List<string>
        {
            $"ALT: {track.Altitude:F0} ft",
            $"RUMBO: {track.Course:F0}°",
            $"VEL: {track.Speed:F0} kt"
        };

        if (track.Mmsi > 0)
            extraParts.Add($"MMSI: {track.Mmsi}");

        if (track.Mod3 > 0)
            extraParts.Add($"M3: {track.Mod3}");

        string authorLine = !track.IsOwnUnit && !string.IsNullOrWhiteSpace(track.SenderName)
            ? $"REMITENTE: {track.SenderName}"
            : string.Empty;

        var card = new TacticalSelectionCard(
            TacticalObjectKind.Track,
            track.IdTacticoHex,
            track.DisplayTitle,
            $"{track.IdentityName} · {track.DimBatName} · {track.ClassName}",
            track.SourceBadge,
            $"LAT {track.Latitude:F5}  |  LON {track.Longitude:F5}",
            string.Join("  ·  ", extraParts),
            string.IsNullOrWhiteSpace(track.Description) ? "Sin observaciones." : track.Description,
            track.AccentHex,
            track.Latitude,
            track.Longitude,
            CanShowTrail: true,
            AuthorLine: authorLine,
            IsOwnUnit: track.IsOwnUnit,
            CanConfirmRx: !track.IsOwnUnit && !track.IsManual,
            CanEdit: CanEditTrack(track));

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (track.IsOwnUnit)
            {
                IsActiveTrailVisible = ShowOwnTrail;
            }
            else if (!keepTrailState)
            {
                IsActiveTrailVisible = false;
                ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), track.IsFriendly);
            }
            SelectedObjectActionText = track.IsOwnUnit
                ? (!_bftService.CanUseBft ? "BFT BLOQ" : (_bftService.IsBftEnabled ? "BFT OFF" : "BFT ON"))
                : (track.IsTransmitted ? "REENVIAR" : "TX ITDL");

            SelectedObject = card;
        });
    }

    private void ShowPoiCard(CopPoiItem poi)
    {
        string authorLine = !string.IsNullOrWhiteSpace(poi.SenderName)
            ? $"REMITENTE: {poi.SenderName}"
            : string.Empty;

        var card = new TacticalSelectionCard(
            TacticalObjectKind.Poi,
            poi.IdTacticoHex,
            poi.DisplayTitle,
            $"POI · {poi.ClassName}",
            poi.SourceBadge,
            $"LAT {poi.Latitude:F5}  |  LON {poi.Longitude:F5}",
            $"ALT: {poi.Altitude:F0} m",
            string.IsNullOrWhiteSpace(poi.Description) ? "Sin descripción." : poi.Description,
            poi.AccentHex,
            poi.Latitude,
            poi.Longitude,
            CanShowTrail: false,
            AuthorLine: authorLine,
            IsOwnUnit: false,
            CanConfirmRx: !poi.IsManual,
            CanEdit: poi.CanEdit);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
            SelectedObjectActionText = poi.IsTransmitted ? "REENVIAR" : "TX ITDL";
            SelectedObject = card;
        });
    }

    private void ShowAoiCard(CopAoiItem aoi)
    {
        string telemetry;
        if (aoi.RadiusKm > 0)
        {
            double radiusMeters = aoi.RadiusKm * ItdlConstants.AoiRadiusToMetersMultiplier;
            string radiusLabel = aoi.RadiusKm >= 1.0f
                ? $"{aoi.RadiusKm:0.##} km"
                : $"{radiusMeters:0.#} m";

            telemetry = $"ALT: {aoi.MinAlt:F0}-{aoi.MaxAlt:F0} ft  ·  RADIO: {radiusLabel}";
        }
        else
        {
            telemetry = $"ALT: {aoi.MinAlt:F0}-{aoi.MaxAlt:F0} ft  ·  VÉRTICES: {aoi.PointsCount}";
        }

        string authorLine = !string.IsNullOrWhiteSpace(aoi.SenderName)
            ? $"REMITENTE: {aoi.SenderName}"
            : string.Empty;

        var card = new TacticalSelectionCard(
            TacticalObjectKind.Aoi,
            aoi.IdTacticoHex,
            aoi.DisplayTitle,
            $"AOI · {aoi.AreaTypeName}",
            aoi.SourceBadge,
            $"CENTRO {aoi.CenterLatitude:F5}, {aoi.CenterLongitude:F5}",
            telemetry,
            string.IsNullOrWhiteSpace(aoi.Description) ? "Sin descripción." : aoi.Description,
            aoi.AccentHex,
            aoi.CenterLatitude,
            aoi.CenterLongitude,
            CanShowTrail: false,
            AuthorLine: authorLine,
            IsOwnUnit: false,
            CanConfirmRx: !aoi.IsManual,
            CanEdit: CanEditAoi(aoi));

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
            SelectedObjectActionText = aoi.IsTransmitted ? "REENVIAR" : "TX ITDL";
            SelectedObject = card;
        });
    }

    private void ShowTxFeedback(string message, bool isError)
    {
        try { _feedbackCts?.Cancel(); } catch { }
        try { _feedbackCts?.Dispose(); } catch { }

        var cts = new CancellationTokenSource();
        _feedbackCts = cts;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            TxFeedbackMessage = message;
            IsTxFeedbackError = isError;
            HasTxFeedback = true;
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3200, cts.Token).ConfigureAwait(false);
                MainThread.BeginInvokeOnMainThread(() => HasTxFeedback = false);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void PublishOwnTrail()
    {
        (double Lon, double Lat)[] snapshot;
        int totalRecorded;
        lock (_ownTrailSync)
        {
            totalRecorded = _ownTrailPoints.Count;
            snapshot = ShowOwnTrail ? _ownTrailPoints.ToArray() : Array.Empty<(double, double)>();
        }

        string status = totalRecorded switch
        {
            0 => "Ruta propia: 0 puntos registrados (cada ≥ 5 m).",
            1 => "Ruta propia: 1 punto inicial registrado (camina ≥ 5 m para trazar línea).",
            _ => $"Ruta propia: {totalRecorded} puntos registrados (cada ≥ 5 m)."
        };

        MainThread.BeginInvokeOnMainThread(() => OwnTrailStatusText = status);
        OwnTrailChanged?.Invoke(snapshot);
    }

    private void RefreshUiCollections()
    {
        var tracksSnap = _tracksById.Values
            .OrderByDescending(t => t.IsOwnUnit)
            .ThenByDescending(t => t.IsFriendly)
            .ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var poisSnap = _poisById.Values
            .OrderBy(p => p.ClassName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var aoisSnap = _aoisById.Values
            .OrderBy(a => a.ClassName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string summary = $"COP: {tracksSnap.Length}T · {poisSnap.Length}P · {aoisSnap.Length}A";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Tracks.Clear();
            foreach (var t in tracksSnap) Tracks.Add(t);

            Pois.Clear();
            foreach (var p in poisSnap) Pois.Add(p);

            Aois.Clear();
            foreach (var a in aoisSnap) Aois.Add(a);

            CopSummaryText = summary;
        });
    }

    private string ResolveAuthorName(
        ReadOnlySpan<byte> remitenteId,
        string? senderIp,
        bool isManual,
        bool isOwnUnit)
    {
        if (isOwnUnit)
            return string.Empty;

        if (!remitenteId.IsEmpty)
        {
            TacticalNode? authorNode = _planRegistry.GetNodeByIdTactico(remitenteId);
            if (authorNode is not null && !string.IsNullOrWhiteSpace(authorNode.NameCpa))
                return authorNode.NameCpa;
        }

        if (isManual)
            return _itdlController.LocalNameCpa ?? "LOCAL";

        if (!string.IsNullOrWhiteSpace(senderIp))
        {
            TacticalNode? byIp = _planRegistry.GetNodeByIpHost(senderIp)
                ?? _planRegistry.GetNodeByIpWan(senderIp);
            if (byIp is not null && !string.IsNullOrWhiteSpace(byIp.NameCpa))
                return byIp.NameCpa;

            return senderIp.Trim();
        }

        return string.Empty;
    }

    private bool IsOwnTrackId(string? idHex) =>
        !string.IsNullOrWhiteSpace(_ownTrackIdHex) &&
        !string.IsNullOrWhiteSpace(idHex) &&
        string.Equals(idHex, _ownTrackIdHex, StringComparison.OrdinalIgnoreCase);

    private static float NormalizeDegrees(float deg)
    {
        float mod = deg % 360f;
        return mod < 0f ? mod + 360f : mod;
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

    private static string ResolveOwnAccentHex(OwnPositionVisualState state) => state switch
    {
        OwnPositionVisualState.Transmitting => "#0EA5E9",
        OwnPositionVisualState.Alert => "#FF2A4B",
        _ => "#22C55E"
    };

    private static string ResolveDimensionFromRole(string? role)
    {
        string r = (role ?? string.Empty).Trim().ToUpperInvariant();
        if (r.Contains("TLATOANI") || r.Contains("HALCON") || r.Contains("HALCÓN") || r.Contains("AIR"))
            return "AIRE";

        if (r.Contains("MAR") || r.Contains("NAVAL") || r.Contains("BUQUE"))
            return "MAR";

        return "TIERRA";
    }
}