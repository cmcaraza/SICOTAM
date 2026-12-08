using SICOTAM.Models;
using SICOTAM.ViewModels;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Tiling;

namespace SICOTAM;

public partial class MainPage : TabbedPage 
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
        mapa.Layers.Add(OpenStreetMap.CreateTileLayer("SICOTAMtype"));

        _miUbicacionLayer = new MyLocationLayer(mapa);
        mapa.Layers.Add(_miUbicacionLayer);

        var (x, y) = SphericalMercator.FromLonLat(-102.5528, 23.6345);
        mapa.Navigator.CenterOnAndZoomTo(new MPoint(x, y), 4500);

        mapControl.Map = mapa;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (BindingContext is MainViewModel vm)
        {
            await vm.InitializeItdlAsync();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.MapVm.StopTracking();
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