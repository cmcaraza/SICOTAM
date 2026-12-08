using CommunityToolkit.Mvvm.ComponentModel;
using SICOTAM.Models;
using SICOTAM.Services;


namespace SICOTAM.ViewModels
{
   
    public partial class MapViewModel : ObservableObject
    {
        private readonly IGpsService _gpsService;

        [ObservableProperty]
        private string _coordinatesText = "GPS: Esperando señal...";

        [ObservableProperty]
        private GpsPosition? _currentPosition;

        public event EventHandler<GpsPosition>? PositionReceived;

        public MapViewModel(IGpsService gpsService)
        {
            _gpsService = gpsService;
            _gpsService.PositionUpdated += OnGpsPositionUpdated;

        }

        public Task StartTrackingAsync() => _gpsService.StartAsync();

        public void StopTracking() => _gpsService.Stop();

        private void OnGpsPositionUpdated(object? sender, GpsPosition position)
        {

            MainThread.BeginInvokeOnMainThread(() =>
            {
                CurrentPosition = position;
                CoordinatesText = $"LAT: {position.Latitude:F5}  |  LON: {position.Longitude:F5}";
                PositionReceived?.Invoke(this, position);
            });

        }
    }

}
