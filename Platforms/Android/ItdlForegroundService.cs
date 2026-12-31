using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;

namespace SICOTAM.Platforms.Android;

[Service(
    Name = "com.edt.sicotamApi.ItdlForegroundService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation)]
public sealed class ItdlForegroundService : Service
{
    public const string ChannelId = "sicotam_itdl_channel";
    public const int NotificationId = 5005;
    public const string ActionStart = "com.edt.sicotamApi.action.START_ITDL_FGS";
    public const string ExtraStatus = "extra_status";

    private static readonly object StatusLock = new();
    private static string _latestStatus = "Enlace táctico ITDL activo";

    private PowerManager.WakeLock? _wakeLock;

    public static bool IsServiceRunning { get; private set; }
    public static bool HasLocationForegroundType { get; private set; }
    public static event Action? TaskRemoved;

    public static bool PrepareStartStatus(string initialStatus)
    {
        lock (StatusLock)
        {
            if (!string.IsNullOrWhiteSpace(initialStatus))
            {
                _latestStatus = initialStatus;
            }

            return IsServiceRunning;
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        string status;
        lock (StatusLock)
        {
            string? intentStatus = intent?.GetStringExtra(ExtraStatus);
            if (string.IsNullOrWhiteSpace(_latestStatus) && !string.IsNullOrWhiteSpace(intentStatus))
            {
                _latestStatus = intentStatus;
            }

            status = string.IsNullOrWhiteSpace(_latestStatus)
                ? "Enlace táctico ITDL activo"
                : _latestStatus;
        }

        EnsureNotificationChannel(this);
        Notification notification = BuildNotification(this, status);

        bool foregroundStarted;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            bool hasLocationPerm =
                CheckSelfPermission(global::Android.Manifest.Permission.AccessFineLocation) == Permission.Granted ||
                CheckSelfPermission(global::Android.Manifest.Permission.AccessCoarseLocation) == Permission.Granted;

            if (hasLocationPerm)
            {
                try
                {
                    StartForeground(
                        NotificationId,
                        notification,
                        ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation);
                    HasLocationForegroundType = true;
                    foregroundStarted = true;
                }
                catch (ForegroundServiceStartNotAllowedException ex) when (OperatingSystem.IsAndroidVersionAtLeast(31))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[ItdlForegroundService] ForegroundServiceStartNotAllowedException con TypeLocation, fallback a TypeConnectedDevice: {ex.Message}");
                    foregroundStarted = TryStartForegroundConnectedDeviceFallback(notification);
                }
                catch (Java.Lang.SecurityException ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[ItdlForegroundService] SecurityException con TypeLocation, fallback a TypeConnectedDevice: {ex.Message}");
                    foregroundStarted = TryStartForegroundConnectedDeviceFallback(notification);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[ItdlForegroundService] Error con TypeLocation ({ex.GetType().Name}), fallback a TypeConnectedDevice: {ex.Message}");
                    foregroundStarted = TryStartForegroundConnectedDeviceFallback(notification);
                }
            }
            else
            {
                foregroundStarted = TryStartForegroundConnectedDeviceFallback(notification);
            }
        }
        else
        {
            StartForeground(NotificationId, notification);
            HasLocationForegroundType = true;
            foregroundStarted = true;
        }

        if (!foregroundStarted)
        {
            IsServiceRunning = false;
            HasLocationForegroundType = false;
            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        AcquireWakeLock();
        IsServiceRunning = true;

        // Reaplicar estado más reciente por si llegó un UpdateNotification justo antes de OnStartCommand
        UpdateNotification(this, status);

        System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Activo en primer plano: {status}");
        return StartCommandResult.NotSticky;
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        System.Diagnostics.Debug.WriteLine("[ItdlForegroundService] App cerrada desde Recientes (OnTaskRemoved).");

        try
        {
            TaskRemoved?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Error en TaskRemoved: {ex.Message}");
        }

        IsServiceRunning = false;
        HasLocationForegroundType = false;
        ReleaseWakeLock();

        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }

        StopSelf();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        IsServiceRunning = false;
        HasLocationForegroundType = false;
        ReleaseWakeLock();

        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }

        System.Diagnostics.Debug.WriteLine("[ItdlForegroundService] Servicio detenido y recursos liberados.");
        base.OnDestroy();
    }

    public static void PromoteLocationTypeIfNeeded(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) || !IsServiceRunning || HasLocationForegroundType)
            return;

        bool hasLocationPerm =
            context.CheckSelfPermission(global::Android.Manifest.Permission.AccessFineLocation) == Permission.Granted ||
            context.CheckSelfPermission(global::Android.Manifest.Permission.AccessCoarseLocation) == Permission.Granted;

        if (!hasLocationPerm)
            return;

        try
        {
            string status;
            lock (StatusLock)
            {
                status = string.IsNullOrWhiteSpace(_latestStatus)
                    ? "Enlace táctico ITDL activo"
                    : _latestStatus;
            }

            using var intent = new Intent(context, typeof(ItdlForegroundService));
            intent.SetAction(ActionStart);
            intent.PutExtra(ExtraStatus, status);
            context.StartForegroundService(intent);
        }
        catch (ForegroundServiceStartNotAllowedException ex) when (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] ForegroundServiceStartNotAllowedException promoviendo TypeLocation: {ex.Message}");
        }
        catch (Java.Lang.SecurityException ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] SecurityException promoviendo TypeLocation: {ex.Message}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Error promoviendo TypeLocation: {ex.Message}");
        }
    }

    private bool TryStartForegroundConnectedDeviceFallback(Notification notification)
    {
        HasLocationForegroundType = false;

        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(NotificationId, notification);
            return true;
        }

        try
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeConnectedDevice);
            return true;
        }
        catch (ForegroundServiceStartNotAllowedException ex) when (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] ForegroundServiceStartNotAllowedException en fallback TypeConnectedDevice: {ex.Message}");
            return false;
        }
        catch (Java.Lang.SecurityException ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] SecurityException en fallback TypeConnectedDevice: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] Error en fallback TypeConnectedDevice: {ex.Message}");
            return false;
        }
    }

    public static void UpdateNotification(Context context, string statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
            return;

        lock (StatusLock)
        {
            _latestStatus = statusText;
        }

        if (!IsServiceRunning)
            return;

        try
        {
            EnsureNotificationChannel(context);
            Notification notification = BuildNotification(context, statusText);
            var manager = NotificationManagerCompat.From(context);
            manager.Notify(NotificationId, notification);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Error actualizando notificación: {ex.Message}");
        }
    }

    private static void EnsureNotificationChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return;

        if (context.GetSystemService(NotificationService) is not NotificationManager manager)
            return;

        if (manager.GetNotificationChannel(ChannelId) is not null)
            return;

        var channel = new NotificationChannel(
            ChannelId,
            "SICOTAM Enlace Táctico ITDL",
            NotificationImportance.Low)
        {
            Description = "Mantiene activo el enlace táctico UDP Multicast con radios Harris en segundo plano."
        };
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }

    private static Notification BuildNotification(Context context, string statusText)
    {
        Intent? launchIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        PendingIntent? contentIntent = null;

        if (launchIntent is not null)
        {
            launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            PendingIntentFlags pendingFlags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                pendingFlags |= PendingIntentFlags.Immutable;
            }

            contentIntent = PendingIntent.GetActivity(context, 0, launchIntent, pendingFlags);
        }

        var builder = new NotificationCompat.Builder(context, ChannelId)
            .SetContentTitle("SICOTAM — Enlace ITDL")
            .SetContentText(statusText)
            .SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetCategory(NotificationCompat.CategoryService)
            .SetPriority(NotificationCompat.PriorityLow)
            .SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate);

        if (contentIntent is not null)
        {
            builder.SetContentIntent(contentIntent);
        }

        return builder.Build()!;
    }

    private void AcquireWakeLock()
    {
        try
        {
            if (_wakeLock is not null && _wakeLock.IsHeld)
                return;

            if (GetSystemService(PowerService) is PowerManager powerManager)
            {
                _wakeLock = powerManager.NewWakeLock(WakeLockFlags.Partial, "SICOTAM::ItdlRadioWakeLock");
                _wakeLock?.SetReferenceCounted(false);
                _wakeLock?.Acquire();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] No se pudo adquirir WakeLock: {ex.Message}");
        }
    }

    private void ReleaseWakeLock()
    {
        try
        {
            if (_wakeLock is not null && _wakeLock.IsHeld)
            {
                _wakeLock.Release();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Error liberando WakeLock: {ex.Message}");
        }
        finally
        {
            _wakeLock?.Dispose();
            _wakeLock = null;
        }
    }
}