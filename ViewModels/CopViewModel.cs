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

namespace SICOTAM.ViewModels;

public sealed partial class CopViewModel : ObservableObject
{
    private readonly IItdlController _itdlController;
    private readonly ITacticalCatalogService _catalogService;
    private readonly IMissionDatabaseService _missionDb;
    private readonly ITacticalLogService _logService;

    private readonly ConcurrentDictionary<string, CopTrackItem> _tracksById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopPoiItem> _poisById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CopAoiItem> _aoisById = new(StringComparer.OrdinalIgnoreCase);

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

    public bool IsTracksTabSelected => ActiveSummaryTab == CopSummaryTab.Tracks;
    public bool IsPoisTabSelected => ActiveSummaryTab == CopSummaryTab.Pois;
    public bool IsAoisTabSelected => ActiveSummaryTab == CopSummaryTab.Aois;
    public bool HasSelectedObject => SelectedObject is not null;

    public CopViewModel(
        IItdlController itdlController,
        ITacticalCatalogService catalogService,
        IMissionDatabaseService missionDb,
        ITacticalLogService logService)
    {
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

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
                entity.UpdatedUtcMs);
        }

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
            IsSummaryPanelOpen = false;
            IsActiveTrailVisible = false;
            CopSummaryText = "COP: 0T · 0P · 0A";
        });

        ActiveTrailChanged?.Invoke(Array.Empty<(double, double)>(), true);
        TracksChanged?.Invoke();
        PoisChanged?.Invoke();
        AoisChanged?.Invoke();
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
    private void ToggleSummaryPanel()
    {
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

        IsSummaryPanelOpen = false;
        ShowTrackCard(track);
        CenterOnCoordinatesRequested?.Invoke(track.Latitude, track.Longitude);
    }

    [RelayCommand]
    private void FocusPoi(CopPoiItem? poi)
    {
        if (poi is null)
            return;

        IsSummaryPanelOpen = false;
        ShowPoiCard(poi);
        CenterOnCoordinatesRequested?.Invoke(poi.Latitude, poi.Longitude);
    }

    [RelayCommand]
    private void FocusAoi(CopAoiItem? aoi)
    {
        if (aoi is null)
            return;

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

    private void OnTrackReceived(TacticalTrack track, string senderIp)
    {
        // Política B (fail-closed): validar los 3 catálogos doctrinales en catalogs.db
        if (!_catalogService.TryValidateTrackCatalogs(
                track.DimBatTrack.Span,
                track.IdentityTrack.Span,
                track.ClassTrack.Span,
                out var resolved) || resolved is null)
        {
            _logService.Log("RX-ERR", "ITDL(TRK) descartado (catálogo no sincronizado)");
            return;
        }

        // Normalizar fuente como ITDL (paridad con sp_InsertTrackITDL)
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
        // Política B (fail-closed): validar class_POI
        if (!_catalogService.TryValidatePoiCatalogs(poi.PoiClass.Span, out var poiClass) || poiClass is null)
        {
            _logService.Log("RX-ERR", "ITDL(POI) descartado (catálogo no sincronizado)");
            return;
        }

        // Normalizar fuente como ITDL (paridad con sp_InsertPOI_ITDL)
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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        _poisById[idHex] = item;
        _ = _missionDb.UpsertPoiAsync(poi, senderIp);

        RefreshUiCollections();
        PoisChanged?.Invoke();
    }

    private void OnAoiReceived(AreaOfInterest aoi, string senderIp)
    {
        // Política B (fail-closed): validar class_AOI y type_AOI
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

        // Normalizar fuente como ITDL (paridad con sp_InsertAOI_ITDL)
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
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        _aoisById[idHex] = item;
        _ = _missionDb.UpsertAoiAsync(aoi, senderIp);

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
            .OrderByDescending(t => t.IsFriendly)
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
}