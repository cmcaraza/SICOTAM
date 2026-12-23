using System.Collections.Concurrent;
using System.Collections.ObjectModel;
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
using SICOTAM.Services;
using SICOTAM.Protocol.Nmea;

namespace SICOTAM.ViewModels;

public sealed partial class CopViewModel : ObservableObject
{
    private readonly IItdlController _itdlController;
    private readonly ITacticalCatalogService _catalogService;
    private readonly IMissionDatabaseService _missionDb;
    private readonly ITacticalLogService _logService;
    private readonly IAppNavigationService _navigationService;

    private readonly ConcurrentDictionary<string, CopTrackItem> _tracksById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopPoiItem> _poisById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopAoiItem> _aoisById = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _ownTrailSync = new();
    private readonly List<(double Lon, double Lat)> _ownTrailPoints = [];
    private string? _ownTrackIdHex;

    public event Action<IReadOnlyList<(double Lon, double Lat)>>? OwnTrailChanged;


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
    public event Action<double, double>? CenterOnCoordinatesRequested;
    public event Action? MapLabelsVisibilityChanged;


    [ObservableProperty]
    private bool _showOwnTrail = true;

    [ObservableProperty]
    private string _ownTrailStatusText = "Ruta propia: 0 puntos registrados (cada ≥ 10 m).";

    partial void OnShowOwnTrailChanged(bool value) => PublishOwnTrail();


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

    // Estado del Menú Radial tipo ATAK sobre el mapa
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

    // Aviso visual breve tras transmitir por ITDL
    [ObservableProperty]
    private bool _hasTxFeedback;

    [ObservableProperty]
    private string _txFeedbackMessage = string.Empty;

    [ObservableProperty]
    private bool _isTxFeedbackError;

    public bool IsTracksTabSelected => ActiveSummaryTab == CopSummaryTab.Tracks;
    public bool IsPoisTabSelected => ActiveSummaryTab == CopSummaryTab.Pois;
    public bool IsAoisTabSelected => ActiveSummaryTab == CopSummaryTab.Aois;
    public bool HasSelectedObject => SelectedObject is not null;

    public CopViewModel(
        IItdlController itdlController,
        ITacticalCatalogService catalogService,
        IMissionDatabaseService missionDb,
        ITacticalLogService logService,
        IAppNavigationService navigationService)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));

        _itdlController.TrackReceived += OnTrackReceived;
        _itdlController.PoiReceived += OnPoiReceived;
        _itdlController.AoiReceived += OnAoiReceived;

    }

    public IReadOnlyCollection<CopTrackItem> GetTracksSnapshot() => _tracksById.Values.ToArray();
    public IReadOnlyCollection<CopPoiItem> GetPoisSnapshot() => _poisById.Values.ToArray();
    public IReadOnlyCollection<CopAoiItem> GetAoisSnapshot() => _aoisById.Values.ToArray();

    partial void OnShowMapLabelsChanged(bool value)
    {
        MapLabelsVisibilityChanged?.Invoke();
    }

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

        string idHex = Convert.ToHexString(track.IdTactico.Span);
        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion);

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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        await _missionDb.SaveManualTrackAsync(track, _itdlController.LocalIpHost).ConfigureAwait(false);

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

        string idHex = Convert.ToHexString(poi.IdTactico.Span);
        var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);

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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        await _missionDb.UpsertPoiAsync(
            poi,
            _itdlController.LocalIpHost ?? string.Empty,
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

        byte[] wkbBytes = aoi.AoiCoordPoligon.ToByteArray();
        DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(wkbBytes, aoiType.Descripcion, aoi.Radius);
        if (decoded is null)
            return false;

        string idHex = Convert.ToHexString(aoi.IdTactico.Span);
        var (_, _, accentHex) = TacticalSymbologyFactory.ResolveAoiColors(aoiClass.Descripcion);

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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        await _missionDb.UpsertAoiAsync(
            aoi,
            _itdlController.LocalIpHost ?? string.Empty,
            isManual: true,
            isTransmitted: false).ConfigureAwait(false);

        _aoisById[idHex] = item;
        RefreshUiCollections();
        AoisChanged?.Invoke();
        CenterOnCoordinatesRequested?.Invoke(item.CenterLatitude, item.CenterLongitude);

        _logService.Log("MANUAL", $"AOI creada localmente ({aoiClass.Descripcion} / {aoiType.Descripcion})");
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
            new DateTimeOffset(fix.UtcTimestamp).ToUnixTimeMilliseconds());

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

    private static string ResolveDimensionFromRole(string? role)
    {
        string r = (role ?? string.Empty).Trim().ToUpperInvariant();
        if (r.Contains("TLATOANI") || r.Contains("HALCON") || r.Contains("HALCÓN") || r.Contains("AIR"))
            return "AIRE";

        if (r.Contains("MAR") || r.Contains("NAVAL") || r.Contains("BUQUE"))
            return "MAR";

        return "TIERRA";
    }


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
                entity.ReceivedUtcMs);
        }

        IReadOnlyList<PoiEntity> savedPois = await _missionDb.GetAllPoisAsync().ConfigureAwait(false);
        foreach (var entity in savedPois)
        {
            if (!_catalogService.TryValidatePoiCatalogs(entity.PoiClass, out var poiClass) || poiClass is null)
                continue;

            var (_, accentHex) = TacticalSymbologyFactory.ResolvePoiColors(poiClass.Descripcion);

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
                entity.UpdatedUtcMs);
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
                entity.UpdatedUtcMs);
        }

        IReadOnlyList<TrackHistoryEntity> ownHistory = await _missionDb.GetOwnRouteTrailAsync(500).ConfigureAwait(false);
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
                Mmsi: 0, Mod1: 0, Mod2: 0, Mod3: 0,
                "Última posición propia restaurada de misión",
                "#38BDF8",
                IsFriendly: true,
                IsRestored: true,
                IsManual: false,
                IsTransmitted: false,
                lastOwn.ReceivedUtcMs,
                IsOwnUnit: true);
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

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Tracks.Clear();
            Pois.Clear();
            Aois.Clear();
            SelectedObject = null;
            IsRadialMenuOpen = false;
            IsSummaryPanelOpen = false;
            IsActiveTrailVisible = false;
            HasTxFeedback = false;
            CopSummaryText = "COP: 0T · 0P · 0A";
        });

        ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
        TracksChanged?.Invoke();
        PoisChanged?.Invoke();
        AoisChanged?.Invoke();


        lock (_ownTrailSync)
        {
            _ownTrailPoints.Clear();
        }
        _ownTrackIdHex = null;
        PublishOwnTrail();

    }

    // ==================== MENÚ RADIAL TIPO ATAK ====================

    public void OpenRadialMenuFromMap(TacticalObjectKind kind, string idTacticoHex)
    {
        if (string.IsNullOrWhiteSpace(idTacticoHex))
            return;

        string title;
        string subtitle;
        string badge;
        bool alreadySentOrRemote;

        switch (kind)
        {
            case TacticalObjectKind.Track when _tracksById.TryGetValue(idTacticoHex, out var track):
                title = track.DisplayTitle;
                subtitle = $"{track.IdentityName} · {track.DimBatName}";
                badge = track.SourceBadge;
                alreadySentOrRemote = !track.IsManual || track.IsTransmitted;
                break;

            case TacticalObjectKind.Poi when _poisById.TryGetValue(idTacticoHex, out var poi):
                title = poi.DisplayTitle;
                subtitle = $"POI · {poi.ClassName}";
                badge = poi.SourceBadge;
                alreadySentOrRemote = !poi.IsManual || poi.IsTransmitted;
                break;

            case TacticalObjectKind.Aoi when _aoisById.TryGetValue(idTacticoHex, out var aoi):
                title = aoi.DisplayTitle;
                subtitle = $"AOI · {aoi.AreaTypeName}";
                badge = aoi.SourceBadge;
                alreadySentOrRemote = !aoi.IsManual || aoi.IsTransmitted;
                break;

            default:
                return;
        }

        _radialTargetKind = kind;
        _radialTargetIdHex = idTacticoHex;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            SelectedObject = null;
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);

            RadialMenuTitle = title;
            RadialMenuSubtitle = subtitle;
            RadialMenuSourceBadge = badge;
            RadialMenuTransmitText = alreadySentOrRemote ? "REENVIAR" : "TX ITDL";
            IsRadialMenuOpen = true;
        });
    }

    [RelayCommand]
    private void CloseRadialMenu()
    {
        IsRadialMenuOpen = false;
    }

    [RelayCommand]
    private void OpenDetailsFromRadial()
    {
        IsRadialMenuOpen = false;
        SelectFeatureFromMap(_radialTargetKind, _radialTargetIdHex);
    }

    [RelayCommand]
    private async Task TransmitFromRadialAsync()
    {
        TacticalObjectKind kind = _radialTargetKind;
        string idHex = _radialTargetIdHex;
        IsRadialMenuOpen = false;

        await TransmitByKindAndIdAsync(kind, idHex);
    }

    [RelayCommand]
    private async Task TransmitSelectedObjectAsync()
    {
        if (SelectedObject is not { } current)
            return;

        await TransmitByKindAndIdAsync(current.Kind, current.IdTacticoHex);
    }

    // ==================== ACCIONES ⋮ EN RESUMEN COP ====================

    [RelayCommand]
    private async Task OpenTrackActionsAsync(CopTrackItem? track)
    {
        if (track is null)
            return;

        string txOption = (!track.IsManual || track.IsTransmitted)
            ? "Reenviar por ITDL"
            : "Enviar por ITDL";

        string? choice = await _navigationService.ShowActionSheetAsync(
            $"{track.DisplayTitle} [{track.SourceBadge}]",
            "Cancelar",
            txOption,
            "Ver detalles",
            "Centrar en mapa");

        if (choice == txOption)
        {
            await TransmitByKindAndIdAsync(TacticalObjectKind.Track, track.IdTacticoHex);
        }
        else if (choice == "Ver detalles")
        {
            FocusTrack(track);
        }
        else if (choice == "Centrar en mapa")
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

        string txOption = (!poi.IsManual || poi.IsTransmitted)
            ? "Reenviar por ITDL"
            : "Enviar por ITDL";

        string? choice = await _navigationService.ShowActionSheetAsync(
            $"{poi.DisplayTitle} [{poi.SourceBadge}]",
            "Cancelar",
            txOption,
            "Ver detalles",
            "Centrar en mapa");

        if (choice == txOption)
        {
            await TransmitByKindAndIdAsync(TacticalObjectKind.Poi, poi.IdTacticoHex);
        }
        else if (choice == "Ver detalles")
        {
            FocusPoi(poi);
        }
        else if (choice == "Centrar en mapa")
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

        string txOption = (!aoi.IsManual || aoi.IsTransmitted)
            ? "Reenviar por ITDL"
            : "Enviar por ITDL";

        string? choice = await _navigationService.ShowActionSheetAsync(
            $"{aoi.DisplayTitle} [{aoi.SourceBadge}]",
            "Cancelar",
            txOption,
            "Ver detalles",
            "Centrar en mapa");

        if (choice == txOption)
        {
            await TransmitByKindAndIdAsync(TacticalObjectKind.Aoi, aoi.IdTacticoHex);
        }
        else if (choice == "Ver detalles")
        {
            FocusAoi(aoi);
        }
        else if (choice == "Centrar en mapa")
        {
            IsSummaryPanelOpen = false;
            CenterOnCoordinatesRequested?.Invoke(aoi.CenterLatitude, aoi.CenterLongitude);
        }
    }

    // ==================== SELECCIÓN, RESUMEN E HISTORICOS ====================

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
    private void ToggleSummaryPanel()
    {
        IsRadialMenuOpen = false;
        IsSummaryPanelOpen = !IsSummaryPanelOpen;
    }

    [RelayCommand]
    private void CloseSummaryPanel()
    {
        IsSummaryPanelOpen = false;
    }

    [RelayCommand]
    private void SelectSummaryTab(string? tabName)
    {
        if (Enum.TryParse<CopSummaryTab>(tabName, ignoreCase: true, out var target))
        {
            ActiveSummaryTab = target;
        }
    }

    [RelayCommand]
    private void FocusTrack(CopTrackItem? track)
    {
        if (track is null)
            return;

        IsRadialMenuOpen = false;
        IsSummaryPanelOpen = false;
        ShowTrackCard(track);
        CenterOnCoordinatesRequested?.Invoke(track.Latitude, track.Longitude);
    }

    [RelayCommand]
    private void FocusPoi(CopPoiItem? poi)
    {
        if (poi is null)
            return;

        IsRadialMenuOpen = false;
        IsSummaryPanelOpen = false;
        ShowPoiCard(poi);
        CenterOnCoordinatesRequested?.Invoke(poi.Latitude, poi.Longitude);
    }

    [RelayCommand]
    private void FocusAoi(CopAoiItem? aoi)
    {
        if (aoi is null)
            return;

        IsRadialMenuOpen = false;
        IsSummaryPanelOpen = false;
        ShowAoiCard(aoi);
        CenterOnCoordinatesRequested?.Invoke(aoi.CenterLatitude, aoi.CenterLongitude);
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

        if (!string.IsNullOrWhiteSpace(_ownTrackIdHex) &&
            string.Equals(current.IdTacticoHex, _ownTrackIdHex, StringComparison.OrdinalIgnoreCase))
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
            await _missionDb.GetTrackTrailAsync(current.IdTacticoHex, maxPoints: 150).ConfigureAwait(false);

        var coords = history
            .Select(p => ((double)p.LonTrack, (double)p.LatTrack))
            .ToArray();

        bool isFriendly = _tracksById.TryGetValue(current.IdTacticoHex, out var track) && track.IsFriendly;

        MainThread.BeginInvokeOnMainThread(() => IsActiveTrailVisible = coords.Length >= 2);
        ActiveTrailChanged?.Invoke(coords, isFriendly);
    }

    // ==================== MOTOR DE TRANSMISIÓN TX ITDL ====================

    private async Task TransmitByKindAndIdAsync(TacticalObjectKind kind, string idHex)
    {
        if (string.IsNullOrWhiteSpace(idHex))
            return;

        byte[] itdlSourceHash = _catalogService.GetItdlSourceHash();

        switch (kind)
        {
            case TacticalObjectKind.Track:
                {
                    TrackHistoryEntity? entity = await _missionDb.GetLatestTrackByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("No se encontró la traza en BD cifrada.", isError: true);
                        return;
                    }

                    var protoTrack = new TacticalTrack
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        Mmsi = entity.Mmsi,
                        TgtRepDesc = ByteString.CopyFrom(itdlSourceHash),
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
                        CallSignTrack = Truncate(entity.CallSignTrack, 150),
                        DescTrack = Truncate(entity.DescTrack, 250)
                    };

                    bool sent = await _itdlController.SendTrackAsync(protoTrack).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("Traza no enviada: enlace ITDL inactivo o sin Wi-Fi.", isError: true);
                        return;
                    }

                    if (_tracksById.TryGetValue(idHex, out var existing))
                    {
                        if (existing.IsManual)
                        {
                            await _missionDb.MarkTrackTransmittedAsync(idHex).ConfigureAwait(false);
                            existing = existing with { IsTransmitted = true };
                            _tracksById[idHex] = existing;
                            RefreshUiCollections();
                        }

                        if (SelectedObject is { Kind: TacticalObjectKind.Track } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowTrackCard(existing, keepTrailState: true);
                        }

                        ShowTxFeedback($"✓ Traza '{existing.DisplayTitle}' transmitida por ITDL.", isError: false);
                    }
                    break;
                }

            case TacticalObjectKind.Poi:
                {
                    PoiEntity? entity = await _missionDb.GetPoiByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("No se encontró el POI en BD cifrada.", isError: true);
                        return;
                    }

                    var protoPoi = new PointOfInterest
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        PoiName = Truncate(entity.PoiName, 50),
                        PoiLatitude = entity.PoiLatitude,
                        PoiLongitude = entity.PoiLongitude,
                        PoiAltitude = entity.PoiAltitude,
                        PoiSource = ByteString.CopyFrom(itdlSourceHash),
                        PoiClass = ByteString.CopyFrom(entity.PoiClass),
                        PoiDescription = Truncate(entity.PoiDescription, 250)
                    };

                    bool sent = await _itdlController.SendPoiAsync(protoPoi).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("POI no enviado: enlace ITDL inactivo o sin Wi-Fi.", isError: true);
                        return;
                    }

                    if (_poisById.TryGetValue(idHex, out var existing))
                    {
                        if (existing.IsManual)
                        {
                            await _missionDb.MarkPoiTransmittedAsync(idHex).ConfigureAwait(false);
                            existing = existing with { IsTransmitted = true };
                            _poisById[idHex] = existing;
                            RefreshUiCollections();
                        }

                        if (SelectedObject is { Kind: TacticalObjectKind.Poi } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowPoiCard(existing);
                        }

                        ShowTxFeedback($"✓ POI '{existing.DisplayTitle}' transmitido por ITDL.", isError: false);
                    }
                    break;
                }

            case TacticalObjectKind.Aoi:
                {
                    AoiEntity? entity = await _missionDb.GetAoiByIdAsync(idHex).ConfigureAwait(false);
                    if (entity is null)
                    {
                        ShowTxFeedback("No se encontró la AOI en BD cifrada.", isError: true);
                        return;
                    }

                    var protoAoi = new AreaOfInterest
                    {
                        IdTactico = ByteString.CopyFrom(entity.IdTactico),
                        AoiPoints = entity.AoiPoints,
                        AoiMinAlt = entity.AoiMinAlt,
                        AoiMaxAlt = entity.AoiMaxAlt,
                        AoiCoordPoligon = ByteString.CopyFrom(entity.AoiCoordPoligon),
                        Radius = entity.Radius,
                        AoiSource = ByteString.CopyFrom(itdlSourceHash),
                        AoiClass = ByteString.CopyFrom(entity.AoiClass),
                        AoiDescription = Truncate(entity.AoiDescription, 250),
                        AoiAreaType = ByteString.CopyFrom(entity.AoiAreaType)
                    };

                    bool sent = await _itdlController.SendAoiAsync(protoAoi).ConfigureAwait(false);
                    if (!sent)
                    {
                        ShowTxFeedback("AOI no enviada: enlace ITDL inactivo o sin Wi-Fi.", isError: true);
                        return;
                    }

                    if (_aoisById.TryGetValue(idHex, out var existing))
                    {
                        if (existing.IsManual)
                        {
                            await _missionDb.MarkAoiTransmittedAsync(idHex).ConfigureAwait(false);
                            existing = existing with { IsTransmitted = true };
                            _aoisById[idHex] = existing;
                            RefreshUiCollections();
                        }

                        if (SelectedObject is { Kind: TacticalObjectKind.Aoi } sel &&
                            string.Equals(sel.IdTacticoHex, idHex, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowAoiCard(existing);
                        }

                        ShowTxFeedback($"✓ AOI '{existing.DisplayTitle}' transmitida por ITDL.", isError: false);
                    }
                    break;
                }
        }
    }

    private void ShowTxFeedback(string message, bool isError)
    {
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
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

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        string trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }

    // ==================== RECEPCIÓN RX ITDL ====================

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
        var (_, accentHex, isFriendly) = TacticalSymbologyFactory.ResolveTrackColors(
            resolved.Identity.Descripcion,
            resolved.TrackClass.Descripcion);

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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        _poisById[idHex] = item;
        _ = _missionDb.UpsertPoiAsync(poi, senderIp, isManual: false, isTransmitted: false);

        RefreshUiCollections();
        PoisChanged?.Invoke();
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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        _aoisById[idHex] = item;
        _ = _missionDb.UpsertAoiAsync(aoi, senderIp, isManual: false, isTransmitted: false);

        RefreshUiCollections();
        AoisChanged?.Invoke();
    }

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
            CanShowTrail: true);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!keepTrailState)
            {
                IsActiveTrailVisible = false;
                ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), track.IsFriendly);
            }

            SelectedObject = card;
        });
    }

    private void ShowPoiCard(CopPoiItem poi)
    {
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
            CanShowTrail: false);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
            SelectedObject = card;
        });
    }

    private void ShowAoiCard(CopAoiItem aoi)
    {
        string telemetry;
        if (aoi.RadiusKm > 0)
        {
            string radiusLabel = aoi.RadiusKm >= 1.0f
                ? $"{aoi.RadiusKm:0.##} km"
                : $"{aoi.RadiusKm * 1000f:0.#} m";

            telemetry = $"ALT: {aoi.MinAlt:F0}-{aoi.MaxAlt:F0} ft  ·  RADIO: {radiusLabel}";
        }
        else
        {
            telemetry = $"ALT: {aoi.MinAlt:F0}-{aoi.MaxAlt:F0} ft  ·  VÉRTICES: {aoi.PointsCount}";
        }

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
            CanShowTrail: false);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsActiveTrailVisible = false;
            ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
            SelectedObject = card;
        });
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

    public IReadOnlyList<(double Lon, double Lat)> GetOwnTrailSnapshot()
    {
        lock (_ownTrailSync)
        {
            return ShowOwnTrail ? _ownTrailPoints.ToArray() : Array.Empty<(double, double)>();
        }
    }

    public void UpdateOwnPosition(
        byte[] ownIdBytes,
        string callSign,
        string? role,
        double latitude,
        double longitude,
        double? altitudeMeters,
        double? speedMps,
        double? courseDegrees,
        bool isExternalHarris)
    {
        if (ownIdBytes is not { Length: > 0 })
            return;

        string idHex = Convert.ToHexString(ownIdBytes);
        string previousId = _ownTrackIdHex ?? string.Empty;

        // Si antes teníamos ID de respaldo y ahora llegó el del Plan CSV, sustituir sin duplicar
        if (!string.IsNullOrWhiteSpace(previousId) &&
            !string.Equals(previousId, idHex, StringComparison.OrdinalIgnoreCase))
        {
            _tracksById.TryRemove(previousId, out _);
        }

        _ownTrackIdHex = idHex;

        float currentCourse = 0f;
        if (_tracksById.TryGetValue(idHex, out var existing))
        {
            currentCourse = existing.Course;
        }

        // En movimiento (>= 1.2 m/s) manda el rumbo real del GPS/Harris; detenido conserva la brújula
        if (courseDegrees.HasValue && !double.IsNaN(courseDegrees.Value) &&
            (speedMps ?? 0.0) >= 1.2)
        {
            currentCourse = NormalizeDegrees((float)courseDegrees.Value);
        }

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
            latitude,
            longitude,
            altitudeFt,
            currentCourse,
            speedKnots,
            Mmsi: 0,
            Mod1: 0,
            Mod2: 0,
            Mod3: 0,
            sourceDesc,
            "#38BDF8",
            IsFriendly: true,
            IsRestored: false,
            IsManual: false,
            IsTransmitted: false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsOwnUnit: true);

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
            0 => "Ruta propia: 0 puntos registrados (cada ≥ 10 m).",
            1 => "Ruta propia: 1 punto inicial registrado (camina ≥ 10 m para trazar línea).",
            _ => $"Ruta propia: {totalRecorded} puntos registrados (cada ≥ 10 m)."
        };

        MainThread.BeginInvokeOnMainThread(() => OwnTrailStatusText = status);
        OwnTrailChanged?.Invoke(snapshot);
    }

    private static float NormalizeDegrees(float deg)
    {
        float mod = deg % 360f;
        return mod < 0f ? mod + 360f : mod;
    }

}