using CommunityToolkit.Mvvm.ComponentModel;
using SICOTAM.Models;
using SICOTAM.Protocol;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public partial class MapViewModel : ObservableObject
{
    private readonly IGpsService _gpsService;
    private readonly ItdlNetworkOptions _networkOptions;

    [ObservableProperty]
    private string _coordinatesText = "GPS: Esperando señal...";

    [ObservableProperty]
    private GpsPosition? _currentPosition;

    [ObservableProperty]
    private bool _isUsingExternalGps;

    public event EventHandler<GpsPosition>? PositionReceived;

    public MapViewModel(IGpsService gpsService, ItdlNetworkOptions networkOptions)
    {
        _gpsService = gpsService ?? throw new ArgumentNullException(nameof(gpsService));
        _networkOptions = networkOptions ?? throw new ArgumentNullException(nameof(networkOptions));
        _gpsService.PositionUpdated += OnInternalGpsPositionUpdated;
    }

    public async Task SetGpsSourceAsync(bool useExternalHarris)
    {
        IsUsingExternalGps = useExternalHarris;

        if (useExternalHarris)
        {
            _gpsService.Stop();
            MainThread.BeginInvokeOnMainThread(() =>
                CoordinatesText = $"GPS EXT (HARRIS): Esperando NMEA :{_networkOptions.HarrisNmeaPort}...");
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(() =>
                CoordinatesText = "GPS INT: Buscando señal...");
            await _gpsService.StartAsync();
        }
    }

    public Task StartTrackingAsync()
    {
        if (IsUsingExternalGps)
        {
            MainThread.BeginInvokeOnMainThread(() =>
                CoordinatesText = $"GPS EXT (HARRIS): Esperando NMEA :{_networkOptions.HarrisNmeaPort}...");
            return Task.CompletedTask;
        }

        return _gpsService.StartAsync();
    }

    public void StopTracking()
    {
        _gpsService.Stop();
    }

    public void ApplyExternalHarrisPosition(GpsPosition position, string radioNameCpa)
    {
        if (!IsUsingExternalGps)
            return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CurrentPosition = position;
            CoordinatesText = $"HARRIS ({radioNameCpa}) · {position.Latitude:F5}, {position.Longitude:F5}";
            PositionReceived?.Invoke(this, position);
        });
    }
    private void OnInternalGpsPositionUpdated(object? sender, GpsPosition position)
    {
        if (IsUsingExternalGps)
            return;

        string sourceTag = string.IsNullOrWhiteSpace(position.Provider) ? "GPS" : position.Provider;
        string accLabel = position.AccuracyMeters.HasValue
            ? $" ±{position.AccuracyMeters.Value:F0}m"
            : string.Empty;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CurrentPosition = position;
            CoordinatesText = $"{sourceTag}{accLabel} · {position.Latitude:F5}, {position.Longitude:F5}";
            PositionReceived?.Invoke(this, position);
        });
    }
}