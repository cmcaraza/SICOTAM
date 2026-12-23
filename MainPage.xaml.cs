using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Tiling;
using SICOTAM.Mapping;
using SICOTAM.Models;
using SICOTAM.ViewModels;
using Mapsui.Tiling.Layers;


namespace SICOTAM;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private readonly TacticalMapLayerManager _layerManager = new();
    private double _lastGpsSpeedMps;
    private double _lastCompassHeading = double.NaN;
    private DateTime _lastCompassUpdateUtc = DateTime.MinValue;
    private bool _compassAttached;
    private ILayer? _osmLayer;
    private ILayer? _offlineTileLayer;
    private SqliteMbTilesTileSource? _activeMbTilesSource;
    private readonly List<ILayer> _offlineVectorLayers = [];
    private int _vectorReloadVersion;
    private bool _primerCentrado = true;
    private bool _eventsAttached;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;

        InicializarMapa();
    }
    private void InicializarMapa()
    {
        var mapa = new Mapsui.Map();

        // Orden visual táctico: Base offline/OSM (índice 0) -> AOIs -> Estelas -> POIs -> Tracks -> Ubicación
        _layerManager.AttachToMap(mapa);

        mapa.Tapped += OnMapTapped;
        mapControl.Map = mapa;

        // Cargar estado offline persistido antes de tocar OSM (garantiza OPSEC desde el arranque)
        _viewModel.OfflineMapsVm.Initialize();
        ApplyBaseMapLayers(_viewModel.OfflineMapsVm.ActiveMapInfo, _viewModel.OfflineMapsVm.IsOsmEnabled);

        _ = ReloadOfflineVectorLayersAsync(_viewModel.OfflineMapsVm.GetEnabledVectorLayers());

        if (_viewModel.OfflineMapsVm.ActiveMapInfo is { } savedMap)
        {
            CenterMapOnOfflineBounds(savedMap);
        }
        else
        {
            var (x, y) = SphericalMercator.FromLonLat(-102.5528, 23.6345);
            mapa.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 4500);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        AttachViewModelEvents();
        SyncAllCopLayers();
        await _viewModel.InitializeItdlAsync();
    }

    protected override void OnDisappearing()
    {
        DetachViewModelEvents();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.DrawingVm.IsPickingMapPoint)
        {
            _viewModel.DrawingVm.CancelMapPointPickCommand.Execute(null);
            return true;
        }

        if (_viewModel.CopVm.IsRadialMenuOpen)
        {
            _viewModel.CopVm.CloseRadialMenuCommand.Execute(null);
            return true;
        }

        if (_viewModel.CopVm.IsSummaryPanelOpen)
        {
            _viewModel.CopVm.CloseSummaryPanelCommand.Execute(null);
            return true;
        }

        if (_viewModel.CopVm.HasSelectedObject)
        {
            _viewModel.CopVm.CloseSelectionCardCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsAnyPanelOpen)
        {
            _viewModel.ClosePanelCommand.Execute(null);
            return true;
        }

        return true;
    }

    private void AttachViewModelEvents()
    {
        if (_eventsAttached)
            return;

        _viewModel.MapVm.PositionReceived += OnPositionReceived;
        _viewModel.CopVm.TracksChanged += OnTracksChanged;
        _viewModel.CopVm.PoisChanged += OnPoisChanged;
        _viewModel.CopVm.AoisChanged += OnAoisChanged;
        _viewModel.CopVm.ActiveTrailChanged += OnActiveTrailChanged;
        _viewModel.CopVm.CenterOnCoordinatesRequested += OnCenterOnCoordinatesRequested;
        _viewModel.CopVm.MapLabelsVisibilityChanged += SyncAllCopLayers;
        _viewModel.DrawingVm.DraftAoiChanged += OnDraftAoiChanged;

        _viewModel.OfflineMapsVm.BaseMapChanged += OnBaseMapChanged;
        _viewModel.OfflineMapsVm.CenterOnOfflineMapRequested += OnCenterOnOfflineMapRequested;
        _viewModel.OfflineMapsVm.TacticalLayersVisibilityChanged += OnTacticalLayersVisibilityChanged;
        ApplyTacticalLayersVisibility(
            _viewModel.OfflineMapsVm.ShowTracksLayer,
            _viewModel.OfflineMapsVm.ShowPoisLayer,
            _viewModel.OfflineMapsVm.ShowAoisLayer,
            _viewModel.OfflineMapsVm.ShowTrailsLayer);

        _viewModel.OfflineMapsVm.VectorLayersChanged += OnVectorLayersChanged;
        _viewModel.OfflineMapsVm.CenterOnVectorLayerRequested += OnCenterOnVectorLayerRequested;
        _viewModel.CopVm.OwnTrailChanged += OnOwnTrailChanged;
        StartCompassHeading();
        _eventsAttached = true;
    }

    private void DetachViewModelEvents()
    {
        if (!_eventsAttached)
            return;

        _viewModel.MapVm.PositionReceived -= OnPositionReceived;
        _viewModel.CopVm.TracksChanged -= OnTracksChanged;
        _viewModel.CopVm.PoisChanged -= OnPoisChanged;
        _viewModel.CopVm.AoisChanged -= OnAoisChanged;
        _viewModel.CopVm.ActiveTrailChanged -= OnActiveTrailChanged;
        _viewModel.CopVm.CenterOnCoordinatesRequested -= OnCenterOnCoordinatesRequested;
        _viewModel.CopVm.MapLabelsVisibilityChanged -= SyncAllCopLayers;
        _viewModel.DrawingVm.DraftAoiChanged -= OnDraftAoiChanged;
        _viewModel.OfflineMapsVm.BaseMapChanged -= OnBaseMapChanged;
        _viewModel.OfflineMapsVm.CenterOnOfflineMapRequested -= OnCenterOnOfflineMapRequested;
        _viewModel.OfflineMapsVm.TacticalLayersVisibilityChanged -= OnTacticalLayersVisibilityChanged;
        _viewModel.OfflineMapsVm.VectorLayersChanged -= OnVectorLayersChanged;
        _viewModel.OfflineMapsVm.CenterOnVectorLayerRequested -= OnCenterOnVectorLayerRequested;
        _viewModel.CopVm.OwnTrailChanged -= OnOwnTrailChanged;
        StopCompassHeading();

        _eventsAttached = false;
    }

    private void OnMapTapped(object? sender, MapEventArgs e)
    {
        if (!string.Equals(e.GestureType.ToString(), "SingleTap", StringComparison.OrdinalIgnoreCase))
            return;

        // Prioridad 1: captura de coordenadas o vértices AOI desde DIBUJO
        if (_viewModel.DrawingVm.IsPickingMapPoint && e.WorldPosition is { } worldPos)
        {
            var (lon, lat) = SphericalMercator.ToLonLat(worldPos.X, worldPos.Y);
            _viewModel.DrawingVm.ApplyPickedMapCoordinate(lat, lon);
            return;
        }

        // Prioridad 2: selección de objeto en la COP -> abrir menú radial tipo ATAK
        MapInfo mapInfo = e.GetMapInfo(_layerManager.InteractiveLayers);

        if (mapInfo.Feature is { } feature &&
            feature[TacticalMapLayerManager.FeatureKindKey] is TacticalObjectKind kind &&
            feature[TacticalMapLayerManager.FeatureIdKey] is string idHex)
        {
            double tapX = mapControl.Width / 2.0;
            double tapY = mapControl.Height / 2.0;

            if (mapControl.Map is not null)
            {
                double vpW = mapControl.Map.Navigator.Viewport.Width;
                double vpH = mapControl.Map.Navigator.Viewport.Height;

                if (vpW > 0 && vpH > 0 && mapControl.Width > 0 && mapControl.Height > 0)
                {
                    tapX = Math.Clamp(e.ScreenPosition.X / vpW, 0.0, 1.0) * mapControl.Width;
                    tapY = Math.Clamp(e.ScreenPosition.Y / vpH, 0.0, 1.0) * mapControl.Height;
                }
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                PositionRadialMenu(tapX, tapY);
                _viewModel.CopVm.OpenRadialMenuFromMap(kind, idHex);
            });
            return;
        }

        // Toque en zona vacía del mapa: cerrar radial y ficha táctica si estuvieran abiertos
        if (_viewModel.CopVm.IsRadialMenuOpen)
        {
            _viewModel.CopVm.CloseRadialMenuCommand.Execute(null);
        }

        if (_viewModel.CopVm.HasSelectedObject)
        {
            _viewModel.CopVm.CloseSelectionCardCommand.Execute(null);
        }
    }

    private void PositionRadialMenu(double screenX, double screenY)
    {
        const double radialWidth = 224.0;
        const double radialHeight = 148.0;
        const double edgeMargin = 8.0;
        const double topSafeMargin = 72.0;
        const double bottomSafeMargin = 62.0;

        double mapWidth = mapControl.Width > 0 ? mapControl.Width : Width;
        double mapHeight = mapControl.Height > 0 ? mapControl.Height : Height;

        if (mapWidth <= 0 || mapHeight <= 0)
            return;

        double maxX = Math.Max(edgeMargin, mapWidth - radialWidth - edgeMargin);
        double maxY = Math.Max(topSafeMargin, mapHeight - radialHeight - bottomSafeMargin);

        double targetX = Math.Clamp(screenX - (radialWidth / 2.0), edgeMargin, maxX);
        double targetY = Math.Clamp(screenY - (radialHeight / 2.0), topSafeMargin, maxY);

        radialMenuContainer.TranslationX = targetX;
        radialMenuContainer.TranslationY = targetY;
    }

    private void SyncAllCopLayers()
    {
        OnTracksChanged();
        OnPoisChanged();
        OnAoisChanged();
        _ = ReloadOfflineVectorLayersAsync(_viewModel.OfflineMapsVm.GetEnabledVectorLayers());
        OnOwnTrailChanged(_viewModel.CopVm.GetOwnTrailSnapshot());
    }

    private void OnTracksChanged()
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _layerManager.UpdateTracks(
                _viewModel.CopVm.GetTracksSnapshot(),
                _viewModel.CopVm.ShowMapLabels));
    }

    private void OnPoisChanged()
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _layerManager.UpdatePois(
                _viewModel.CopVm.GetPoisSnapshot(),
                _viewModel.CopVm.ShowMapLabels));
    }

    private void OnAoisChanged()
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _layerManager.UpdateAois(
                _viewModel.CopVm.GetAoisSnapshot(),
                _viewModel.CopVm.ShowMapLabels));
    }

    private void OnDraftAoiChanged(
        AoiShapeKind shape,
        IReadOnlyList<(double Lat, double Lon)> vertices,
        float radiusKm)
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _layerManager.UpdateDraftAoi(shape, vertices, radiusKm));
    }

    private void OnActiveTrailChanged(IReadOnlyList<(double Lon, double Lat)> points, bool isFriendly)
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _layerManager.UpdateActiveTrail(points, isFriendly));
    }

    private void OnCenterOnCoordinatesRequested(double latitude, double longitude)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (mapControl.Map is null)
                return;

            var (x, y) = SphericalMercator.FromLonLat(longitude, latitude);
            double currentRes = mapControl.Map.Navigator.Viewport.Resolution;
            double targetRes = currentRes > 0 ? Math.Min(currentRes, 25.0) : 25.0;
            mapControl.Map.Navigator.CenterOnAndZoomTo(new MPoint(x, y), targetRes);
        });
    }

    private void OnOwnTrailChanged(IReadOnlyList<(double Lon, double Lat)> points)
    {
        MainThread.BeginInvokeOnMainThread(() => _layerManager.UpdateOwnTrail(points));
    }

    private void OnPositionReceived(object? sender, GpsPosition position)
    {
        var (lat, lon, _, speedMps, _, _) = position;
        _lastGpsSpeedMps = speedMps ?? 0.0;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_primerCentrado && mapControl.Map is not null)
            {
                var (x, y) = SphericalMercator.FromLonLat(lon, lat);
                mapControl.Map.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 10);
                _primerCentrado = false;
            }
        });
    }

    private void StartCompassHeading()
    {
        if (_compassAttached || !Compass.Default.IsSupported)
            return;

        try
        {
            Compass.Default.ReadingChanged += OnCompassReadingChanged;
            if (!Compass.Default.IsMonitoring)
            {
                Compass.Default.Start(SensorSpeed.UI, applyLowPassFilter: true);
            }
            _compassAttached = true;
        }
        catch
        {
        }
    }

    private void StopCompassHeading()
    {
        if (!_compassAttached)
            return;

        try
        {
            Compass.Default.ReadingChanged -= OnCompassReadingChanged;
            if (Compass.Default.IsMonitoring)
            {
                Compass.Default.Stop();
            }
        }
        catch
        {
        }
        finally
        {
            _compassAttached = false;
        }
    }

    private void OnCompassReadingChanged(object? sender, CompassChangedEventArgs e)
    {
        // Si vas en vehículo o paso rápido, manda el rumbo real del GPS/Harris
        if (_lastGpsSpeedMps >= 1.2)
            return;

        double heading = e.Reading.HeadingMagneticNorth;
        if (double.IsNaN(heading) || double.IsInfinity(heading))
            return;

        DateTime now = DateTime.UtcNow;
        if ((now - _lastCompassUpdateUtc).TotalMilliseconds < 250)
            return;

        if (!double.IsNaN(_lastCompassHeading))
        {
            double diff = Math.Abs(heading - _lastCompassHeading);
            if (diff > 180.0) diff = 360.0 - diff;
            if (diff < 5.0)
                return;
        }

        _lastCompassHeading = heading;
        _lastCompassUpdateUtc = now;
        _viewModel.CopVm.UpdateOwnHeading((float)heading);
    }

    private void OnBaseMapChanged(OfflineMapInfo? activeMap, bool isOsmEnabled)
    {
        if (MainThread.IsMainThread)
        {
            ApplyBaseMapLayers(activeMap, isOsmEnabled);
            return;
        }

        MainThread.BeginInvokeOnMainThread(() => ApplyBaseMapLayers(activeMap, isOsmEnabled));
    }

    private void ApplyBaseMapLayers(OfflineMapInfo? activeMap, bool isOsmEnabled)
    {
        if (mapControl.Map is not { } mapa)
            return;

        if (_offlineTileLayer is not null)
        {
            mapa.Layers.Remove(_offlineTileLayer);
            _offlineTileLayer = null;
        }

        _activeMbTilesSource?.Dispose();
        _activeMbTilesSource = null;

        if (_osmLayer is not null)
        {
            mapa.Layers.Remove(_osmLayer);
        }

        int insertIndex = 0;

        if (isOsmEnabled)
        {
            _osmLayer ??= OpenStreetMap.CreateTileLayer("SICOTAM");
            mapa.Layers.Insert(insertIndex, _osmLayer);
            insertIndex++;
        }

        if (activeMap is not null && File.Exists(activeMap.FilePath))
        {
            try
            {
                _activeMbTilesSource = new SqliteMbTilesTileSource(activeMap.FilePath);
                _offlineTileLayer = new TileLayer(_activeMbTilesSource)
                {
                    Name = $"Offline_{activeMap.DisplayName}"
                };

                mapa.Layers.Insert(insertIndex, _offlineTileLayer);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[OfflineMap] Error cargando MBTiles: {ex.Message}");
                _activeMbTilesSource?.Dispose();
                _activeMbTilesSource = null;
                _offlineTileLayer = null;
            }
        }
    }

    private void OnCenterOnOfflineMapRequested(OfflineMapInfo mapInfo)
    {
        MainThread.BeginInvokeOnMainThread(() => CenterMapOnOfflineBounds(mapInfo));
    }

    private void CenterMapOnOfflineBounds(OfflineMapInfo mapInfo)
    {
        if (mapControl.Map is not { } mapa)
            return;

        var (x, y) = SphericalMercator.FromLonLat(mapInfo.CenterLon, mapInfo.CenterLat);
        int targetZoom = Math.Clamp(mapInfo.MinZoom + 2, mapInfo.MinZoom, mapInfo.MaxZoom);
        double targetRes = 156543.03392804097 / Math.Pow(2, targetZoom);

        mapa.Navigator.CenterOnAndZoomTo(new MPoint(x, y), targetRes);
    }

    private void OnTacticalLayersVisibilityChanged(bool showTracks, bool showPois, bool showAois, bool showTrails)
    {
        MainThread.BeginInvokeOnMainThread(() =>
            ApplyTacticalLayersVisibility(showTracks, showPois, showAois, showTrails));
    }

    private void ApplyTacticalLayersVisibility(bool showTracks, bool showPois, bool showAois, bool showTrails)
    {
        _layerManager.TracksLayer.Enabled = showTracks;
        _layerManager.TracksLayer.DataHasChanged();

        _layerManager.PoisLayer.Enabled = showPois;
        _layerManager.PoisLayer.DataHasChanged();

        _layerManager.AoisLayer.Enabled = showAois;
        _layerManager.AoisLayer.DataHasChanged();

        _layerManager.TrailsLayer.Enabled = showTrails;
        _layerManager.TrailsLayer.DataHasChanged();
        _layerManager.OwnTrailLayer.Enabled = showTrails;
        _layerManager.OwnTrailLayer.DataHasChanged();
    }

    private void OnVectorLayersChanged(IReadOnlyList<OfflineVectorLayerInfo> enabledLayers)
    {
        _ = ReloadOfflineVectorLayersAsync(enabledLayers);
    }

    private async Task ReloadOfflineVectorLayersAsync(IReadOnlyList<OfflineVectorLayerInfo> enabledLayers)
    {
        int version = Interlocked.Increment(ref _vectorReloadVersion);
        bool showLabels = _viewModel.CopVm.ShowMapLabels;
        var builtLayers = new List<ILayer>(enabledLayers.Count);

        await Task.Run(() =>
        {
            foreach (OfflineVectorLayerInfo info in enabledLayers)
            {
                if (version != Volatile.Read(ref _vectorReloadVersion))
                    return;

                try
                {
                    builtLayers.Add(OfflineVectorReader.BuildMapsuiLayer(info, showLabels));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[OfflineVector] Error cargando '{info.DisplayName}': {ex.Message}");
                }
            }
        }).ConfigureAwait(false);

        if (version != Volatile.Read(ref _vectorReloadVersion))
            return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (version != Volatile.Read(ref _vectorReloadVersion) || mapControl.Map is not { } mapa)
                return;

            foreach (ILayer existing in _offlineVectorLayers)
            {
                mapa.Layers.Remove(existing);
            }
            _offlineVectorLayers.Clear();

            // Insertar justo debajo de Tactical_AOIs (siempre arriba del mapa base y debajo de la COP)
            int insertIndex = 0;
            foreach (ILayer layer in mapa.Layers)
            {
                if (ReferenceEquals(layer, _layerManager.AoisLayer))
                    break;
                insertIndex++;
            }

            foreach (ILayer vectorLayer in builtLayers)
            {
                mapa.Layers.Insert(insertIndex, vectorLayer);
                _offlineVectorLayers.Add(vectorLayer);
                insertIndex++;
            }
        });
    }

    private void OnCenterOnVectorLayerRequested(OfflineVectorLayerInfo layerInfo)
    {
        MainThread.BeginInvokeOnMainThread(() => CenterMapOnVectorBounds(layerInfo));
    }

    private void CenterMapOnVectorBounds(OfflineVectorLayerInfo layerInfo)
    {
        if (mapControl.Map is not { } mapa)
            return;

        var (cx, cy) = SphericalMercator.FromLonLat(layerInfo.CenterLon, layerInfo.CenterLat);

        if (layerInfo.HasBounds)
        {
            var (minX, minY) = SphericalMercator.FromLonLat(layerInfo.MinLon!.Value, layerInfo.MinLat!.Value);
            var (maxX, maxY) = SphericalMercator.FromLonLat(layerInfo.MaxLon!.Value, layerInfo.MaxLat!.Value);

            double spanX = Math.Abs(maxX - minX);
            double spanY = Math.Abs(maxY - minY);

            if (spanX > 10.0 || spanY > 10.0)
            {
                double viewW = mapa.Navigator.Viewport.Width > 0 ? mapa.Navigator.Viewport.Width : 800.0;
                double viewH = mapa.Navigator.Viewport.Height > 0 ? mapa.Navigator.Viewport.Height : 450.0;
                double resX = (spanX * 1.25) / viewW;
                double resY = (spanY * 1.25) / viewH;
                double targetRes = Math.Clamp(Math.Max(resX, resY), 2.0, 4500.0);

                mapa.Navigator.CenterOnAndZoomTo(new MPoint(cx, cy), targetRes);
                return;
            }
        }

        mapa.Navigator.CenterOnAndZoomTo(new MPoint(cx, cy), 15.0);
    }


}