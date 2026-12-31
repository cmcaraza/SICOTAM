using SICOTAM.Models;
using SICOTAM.Protocol;

namespace SICOTAM.Services;

public sealed class MauiGpsService : IGpsService
{
    private const double MaxAccuracyMeters = ItdlConstants.MaxGnssAccuracyMeters;
    private const double MaxFixAgeSeconds = ItdlConstants.MaxGpsFixAgeSeconds;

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

            var last = await Geolocation.Default.GetLastKnownLocationAsync();
            if (last is not null)
                EmitPosition(last);

            Geolocation.Default.LocationChanged -= OnLocationChanged;
            Geolocation.Default.LocationChanged += OnLocationChanged;

            if (!Geolocation.Default.IsListeningForeground)
            {
                var request = new GeolocationListeningRequest(
                    GeolocationAccuracy.Best,
                    TimeSpan.FromSeconds(2));

                await Geolocation.Default.StartListeningForegroundAsync(request);
            }

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GPS] Error al iniciar: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        Geolocation.Default.LocationChanged -= OnLocationChanged;
        if (Geolocation.Default.IsListeningForeground)
            Geolocation.Default.StopListeningForeground();
    }

    private void OnLocationChanged(object? sender, GeolocationLocationChangedEventArgs e)
    {
        if (e.Location is not null)
            EmitPosition(e.Location);
    }

    private void EmitPosition(Location loc)
    {
        // Descartar lecturas de mala precisión (interiores / triangulación celular)
        if (loc.Accuracy is null or > MaxAccuracyMeters)
            return;

        // Descartar ubicaciones viejas en caché de Android
        if ((DateTimeOffset.UtcNow - loc.Timestamp).TotalSeconds > MaxFixAgeSeconds)
            return;

        var position = new GpsPosition(
            loc.Latitude,
            loc.Longitude,
            loc.Altitude,
            loc.Speed,
            loc.Course,
            loc.Timestamp.UtcDateTime)
        {
            AccuracyMeters = loc.Accuracy
        };

        LastKnownPosition = position;
        PositionUpdated?.Invoke(this, position);
    }
}