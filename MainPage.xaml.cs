using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Tiling;
using Mapsui.UI.Maui;
using SICOTAM.Models;
using SICOTAM.ViewModels;

namespace SICOTAM;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;
    private MyLocationLayer? _miUbicacionLayer;
    private bool _primerCentrado = true;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;

        InicializarMapa();
        _viewModel.MapVm.PositionReceived += OnPositionReceived;
    }

    private void InicializarMapa()
    {
        var mapa = new Mapsui.Map();
        mapa.Layers.Add(OpenStreetMap.CreateTileLayer("SICOTAM"));

        _miUbicacionLayer = new MyLocationLayer(mapa);
        mapa.Layers.Add(_miUbicacionLayer);

        var (x, y) = SphericalMercator.FromLonLat(-102.5528, 23.6345);
        mapa.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 4500);

        mapControl.Map = mapa;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeItdlAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.IsAnyPanelOpen)
        {
            _viewModel.ClosePanelCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsMenuExpanded)
        {
            _viewModel.ToggleMenuCommand.Execute(null);
            return true;
        }

        return true;
    }

    private void OnPositionReceived(object? sender, GpsPosition position)
    {
        var (x, y) = SphericalMercator.FromLonLat(position.Longitude, position.Latitude);
        var puntoActual = new MPoint(x, y);

        _miUbicacionLayer?.UpdateMyLocation(puntoActual, true);

        if (_primerCentrado && mapControl.Map is not null)
        {
            mapControl.Map.Navigator.CenterOnAndZoomTo(puntoActual, 10);
            _primerCentrado = false;
        }
    }
}