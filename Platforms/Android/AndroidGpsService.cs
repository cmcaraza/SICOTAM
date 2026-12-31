using Android.Content;
using Android.Locations;
using Android.OS;
using SICOTAM.Models;
using SICOTAM.Protocol;
using SICOTAM.Services;
using AndroidLocation = Android.Locations.Location;

namespace SICOTAM.Platforms.Android;

public sealed class AndroidGpsService : IGpsService
{
    private const long GpsMinTimeMs = ItdlConstants.GpsHardwareMinTimeMs;
    private const float GpsMinDistanceMeters = ItdlConstants.GpsHardwareMinDistanceMeters;
    private const long NetworkMinTimeMs = ItdlConstants.NetworkFallbackMinTimeMs;
    private const double MaxGpsAccuracyMeters = ItdlConstants.MaxGnssAccuracyMeters;
    private const double MaxNetworkAccuracyMeters = ItdlConstants.MaxNetworkAccuracyMeters;
    private const double MaxFixAgeSeconds = ItdlConstants.MaxGpsFixAgeSeconds;
    private static readonly TimeSpan GpsPriorityWindow = TimeSpan.FromSeconds(ItdlConstants.GpsPriorityWindowSeconds);

    private readonly object _sync = new();
    private LocationManager? _locationManager;
    private NativeLocationListener? _gpsListener;
    private NativeLocationListener? _networkListener;
    private DateTime _lastValidGpsUtc = DateTime.MinValue;
    private bool _isListening;

    public event EventHandler<GpsPosition>? PositionUpdated;
    public GpsPosition? LastKnownPosition { get; private set; }

    public async Task<bool> StartAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();

            if (status != PermissionStatus.Granted)
                return false;

            // Si ItdlForegroundService arrancó antes del permiso, promoverlo ahora a connectedDevice|location
            ItdlForegroundService.PromoteLocationTypeIfNeeded(global::Android.App.Application.Context);

            await MainThread.InvokeOnMainThreadAsync(StartNativeListeners);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidGpsService] Error al iniciar: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        MainThread.BeginInvokeOnMainThread(StopNativeListeners);
    }

    private void StartNativeListeners()
    {
        lock (_sync)
        {
            if (_isListening)
                return;

            Context context = global::Android.App.Application.Context;
            if (context.GetSystemService(Context.LocationService) is not LocationManager manager)
                return;

            _locationManager = manager;
            _gpsListener = new NativeLocationListener(OnNativeLocationReceived);
            _networkListener = new NativeLocationListener(OnNativeLocationReceived);

            Looper? looper = Looper.MainLooper;

            // 1. Proveedor primario: GNSS puro (GPS/GLONASS/Galileo/BeiDou) cada 1s y 0m de distancia mínima
            if (TryIsProviderEnabled(manager, LocationManager.GpsProvider))
            {
                try
                {
                    manager.RequestLocationUpdates(
                        LocationManager.GpsProvider,
                        GpsMinTimeMs,
                        GpsMinDistanceMeters,
                        _gpsListener,
                        looper);

                    AndroidLocation? lastGps = manager.GetLastKnownLocation(LocationManager.GpsProvider);
                    if (lastGps is not null)
                        OnNativeLocationReceived(lastGps);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AndroidGpsService] Error GPS provider: {ex.Message}");
                }
            }

            // 2. Respaldo temporal (solo se usa si GNSS lleva >10s sin fix)
            if (TryIsProviderEnabled(manager, LocationManager.NetworkProvider))
            {
                try
                {
                    manager.RequestLocationUpdates(
                        LocationManager.NetworkProvider,
                        NetworkMinTimeMs,
                        0f,
                        _networkListener,
                        looper);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AndroidGpsService] Error Network provider: {ex.Message}");
                }
            }

            _isListening = true;
        }
    }

    private void StopNativeListeners()
    {
        lock (_sync)
        {
            if (!_isListening)
                return;

            try
            {
                if (_locationManager is not null)
                {
                    if (_gpsListener is not null)
                        _locationManager.RemoveUpdates(_gpsListener);
                    if (_networkListener is not null)
                        _locationManager.RemoveUpdates(_networkListener);
                }
            }
            catch
            {
            }
            finally
            {
                _gpsListener?.Dispose();
                _networkListener?.Dispose();
                _gpsListener = null;
                _networkListener = null;
                _locationManager = null;
                _isListening = false;
            }
        }
    }

    private void OnNativeLocationReceived(AndroidLocation loc)
    {
        string provider = (loc.Provider ?? string.Empty).Trim().ToLowerInvariant();
        bool isGps = provider == LocationManager.GpsProvider;

        // Validar frescura con reloj monotónico del sistema (inmune a desfase horario)
        if (loc.ElapsedRealtimeNanos > 0)
        {
            double ageSeconds = (SystemClock.ElapsedRealtimeNanos() - loc.ElapsedRealtimeNanos) / 1_000_000_000.0;
            if (ageSeconds > MaxFixAgeSeconds)
                return;
        }

        double? accuracy = loc.HasAccuracy ? loc.Accuracy : null;
        if (!accuracy.HasValue || accuracy.Value <= 0)
            return;

        DateTime nowUtc = DateTime.UtcNow;

        if (isGps)
        {
            if (accuracy.Value > MaxGpsAccuracyMeters)
                return;

            _lastValidGpsUtc = nowUtc;
        }
        else
        {
            // Si tenemos satélites GNSS recientes, ignorar triangulación de red/Wi-Fi
            if ((nowUtc - _lastValidGpsUtc) <= GpsPriorityWindow)
                return;

            if (accuracy.Value > MaxNetworkAccuracyMeters)
                return;
        }

        var position = new GpsPosition(
            loc.Latitude,
            loc.Longitude,
            loc.HasAltitude ? loc.Altitude : null,
            loc.HasSpeed ? loc.Speed : null,
            loc.HasBearing ? loc.Bearing : null,
            DateTimeOffset.FromUnixTimeMilliseconds(loc.Time).UtcDateTime)
        {
            AccuracyMeters = accuracy.Value,
            Provider = isGps ? "GNSS" : "RED"
        };

        LastKnownPosition = position;
        PositionUpdated?.Invoke(this, position);
    }

    private static bool TryIsProviderEnabled(LocationManager manager, string provider)
    {
        try
        {
            return manager.AllProviders?.Contains(provider) == true && manager.IsProviderEnabled(provider);
        }
        catch
        {
            return false;
        }
    }

    private sealed class NativeLocationListener : Java.Lang.Object, ILocationListener
    {
        private readonly Action<AndroidLocation> _onChanged;

        public NativeLocationListener(Action<AndroidLocation> onChanged)
        {
            _onChanged = onChanged;
        }

        public void OnLocationChanged(AndroidLocation location) => _onChanged(location);
        public void OnProviderDisabled(string provider) { }
        public void OnProviderEnabled(string provider) { }

#pragma warning disable CS0618
        public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }
#pragma warning restore CS0618
    }
}