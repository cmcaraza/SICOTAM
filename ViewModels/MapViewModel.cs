using CommunityToolkit.Mvvm.ComponentModel;
using SICOTAM.Models;
using SICOTAM.Protocol;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public partial class MapViewModel : ObservableObject
{
    private static readonly Brush SilentPillBrush = new SolidColorBrush(Color.FromArgb("#22C55E"));
    private static readonly Brush BftTxPillBrush = new SolidColorBrush(Color.FromArgb("#38BDF8"));
    private static readonly Brush AlertPillBrush = new SolidColorBrush(Color.FromArgb("#FF2A4B"));

    private readonly IGpsService _gpsService;
    private readonly ItdlNetworkOptions _networkOptions;
    private readonly IOwnPositionBftService _bftService;

    private string _baseCoordinatesText = "GPS: Esperando señal...";

    [ObservableProperty]
    private string _coordinatesText = "GPS: Esperando señal...";

    [ObservableProperty]
    private GpsPosition? _currentPosition;

    [ObservableProperty]
    private bool _isUsingExternalGps;

    [ObservableProperty]
    private Brush _coordinatesPillStroke = SilentPillBrush;

    public event EventHandler<GpsPosition>? PositionReceived;

    public MapViewModel(
        IGpsService gpsService,
        ItdlNetworkOptions networkOptions,
        IOwnPositionBftService bftService)
    {
        _gpsService = gpsService ?? throw new ArgumentNullException(nameof(gpsService));
        _networkOptions = networkOptions ?? throw new ArgumentNullException(nameof(networkOptions));
        _bftService = bftService ?? throw new ArgumentNullException(nameof(bftService));

        _gpsService.PositionUpdated += OnInternalGpsPositionUpdated;
        _bftService.StateChanged += OnBftStateChanged;
    }

    public async Task SetGpsSourceAsync(bool useExternalHarris)
    {
        IsUsingExternalGps = useExternalHarris;

        if (useExternalHarris)
        {
            _gpsService.Stop();
            _baseCoordinatesText = $"GPS EXT (HARRIS): Esperando NMEA :{_networkOptions.HarrisNmeaPort}...";
        }
        else
        {
            _baseCoordinatesText = "GPS INT: Buscando señal...";
            await _gpsService.StartAsync();
        }

        RefreshCoordinatesPill();
    }

    public Task StartTrackingAsync()
    {
        if (IsUsingExternalGps)
        {
            _baseCoordinatesText = $"GPS EXT (HARRIS): Esperando NMEA :{_networkOptions.HarrisNmeaPort}...";
            RefreshCoordinatesPill();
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

        _baseCoordinatesText = $"HARRIS ({radioNameCpa}) · {position.Latitude:F5}, {position.Longitude:F5}";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CurrentPosition = position;
            RefreshCoordinatesPill();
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

        _baseCoordinatesText = $"{sourceTag}{accLabel} · {position.Latitude:F5}, {position.Longitude:F5}";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CurrentPosition = position;
            RefreshCoordinatesPill();
            PositionReceived?.Invoke(this, position);
        });
    }

    private void OnBftStateChanged() => RefreshCoordinatesPill();

    private void RefreshCoordinatesPill()
    {
        OwnPositionVisualState state = _bftService.CurrentVisualState;
        string? alertText = _bftService.AlertBannerText;

        string display = state switch
        {
            OwnPositionVisualState.Alert when !string.IsNullOrWhiteSpace(alertText) => $"⚠ {alertText}",
            OwnPositionVisualState.Transmitting => $"{_baseCoordinatesText} · BFT TX",
            _ => _baseCoordinatesText
        };

        Brush stroke = state switch
        {
            OwnPositionVisualState.Transmitting => BftTxPillBrush,
            OwnPositionVisualState.Alert => AlertPillBrush,
            _ => SilentPillBrush
        };

        MainThread.BeginInvokeOnMainThread(() =>
        {
            CoordinatesText = display;
            CoordinatesPillStroke = stroke;
        });
    }
}