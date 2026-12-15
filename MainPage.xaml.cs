using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Tiling;
using SICOTAM.Mapping;
using SICOTAM.Models;
using SICOTAM.ViewModels;

namespace SICOTAM;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private readonly TacticalMapLayerManager _layerManager = new();
    private MyLocationLayer? _miUbicacionLayer;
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
        mapa.Layers.Add(OpenStreetMap.CreateTileLayer("SICOTAM"));

        // Orden visual táctico: AOIs debajo -> Estelas -> POIs -> Tracks encima
        _layerManager.AttachToMap(mapa);

        _miUbicacionLayer = new MyLocationLayer(mapa);
        mapa.Layers.Add(_miUbicacionLayer);

        mapa.Tapped += OnMapTapped;

        var (x, y) = SphericalMercator.FromLonLat(-102.5528, 23.6345);
        mapa.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 4500);

        mapControl.Map = mapa;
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
        _eventsAttached = false;
    }

    private void OnMapTapped(object? sender, MapEventArgs e)
    {
        // Solo reaccionar a toque simple (dejamos LongPress reservado para creación de POI/AOI)
        if (!string.Equals(e.GestureType.ToString(), "SingleTap", StringComparison.OrdinalIgnoreCase))
            return;

        MapInfo mapInfo = e.GetMapInfo(_layerManager.InteractiveLayers);

        if (mapInfo.Feature is { } feature &&
            feature[TacticalMapLayerManager.FeatureKindKey] is TacticalObjectKind kind &&
            feature[TacticalMapLayerManager.FeatureIdKey] is string idHex)
        {
            _viewModel.CopVm.SelectFeatureFromMap(kind, idHex);
            return;
        }

        if (_viewModel.CopVm.HasSelectedObject)
        {
            _viewModel.CopVm.CloseSelectionCardCommand.Execute(null);
        }
    }

    private void SyncAllCopLayers()
    {
        OnTracksChanged();
        OnPoisChanged();
        OnAoisChanged();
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

    private void OnPositionReceived(object? sender, GpsPosition position)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var (x, y) = SphericalMercator.FromLonLat(position.Longitude, position.Latitude);
            var puntoActual = new MPoint(x, y);

            _miUbicacionLayer?.UpdateMyLocation(puntoActual, true);

            if (_primerCentrado && mapControl.Map is not null)
            {
                mapControl.Map.Navigator.CenterOnAndZoomTo(puntoActual, 10);
                _primerCentrado = false;
            }
        });
    }
}