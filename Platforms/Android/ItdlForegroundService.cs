using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;

namespace SICOTAM.Platforms.Android;

[Service(
    Name = "com.edt.sicotamApi.ItdlForegroundService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class ItdlForegroundService : Service
{
    public const string ChannelId = "sicotam_itdl_channel";
    public const int NotificationId = 5005;
    public const string ActionStart = "com.edt.sicotamApi.action.START_ITDL_FGS";
    public const string ExtraStatus = "extra_status";

    private static readonly object StatusSync = new();
    private static string _latestStatus = "Enlace táctico ITDL activo";
    private static bool _isServiceRunning;
    internal static event Action? TaskRemoved;

    private PowerManager.WakeLock? _wakeLock;

    public static bool IsServiceRunning
    {
        get
        {
            lock (StatusSync)
            {
                return _isServiceRunning;
            }
        }
    }

    public static bool PrepareStartStatus(string statusText)
    {
        lock (StatusSync)
        {
            _latestStatus = statusText;
            return _isServiceRunning;
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        string status;
        lock (StatusSync)
        {
            if (string.IsNullOrWhiteSpace(_latestStatus))
            {
                _latestStatus = intent?.GetStringExtra(ExtraStatus) ?? "Enlace táctico ITDL activo";
            }

            status = _latestStatus;
            _isServiceRunning = true;
        }

        EnsureNotificationChannel(this);
        Notification notification = BuildNotification(this, status);

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeConnectedDevice);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }

        // Si llegó un UpdateStatus justo mientras corría StartForeground, refrescar con el más reciente
        string? newerStatus = null;
        lock (StatusSync)
        {
            if (!string.Equals(_latestStatus, status, StringComparison.Ordinal))
            {
                newerStatus = _latestStatus;
            }
        }

        if (newerStatus is not null)
        {
            try
            {
                NotificationManagerCompat.From(this)
                    .Notify(NotificationId, BuildNotification(this, newerStatus));
                status = newerStatus;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Error refrescando estado reciente: {ex.Message}");
            }
        }

        AcquireWakeLock();

        System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Activo en primer plano: {status}");
        return StartCommandResult.NotSticky;
    }


    public override void OnTaskRemoved(Intent? rootIntent)
    {
        System.Diagnostics.Debug.WriteLine(
            "[ItdlForegroundService] App cerrada desde Recientes (OnTaskRemoved). Deteniendo enlace ITDL...");

        try
        {
            TaskRemoved?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ItdlForegroundService] Error notificando OnTaskRemoved: {ex.Message}");
        }

        StopSelf();
        base.OnTaskRemoved(rootIntent);
    }


    public override void OnDestroy()
    {
        lock (StatusSync)
        {
            _isServiceRunning = false;
            _latestStatus = string.Empty;
        }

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

    public static void UpdateNotification(Context context, string statusText)
    {
        bool running;
        lock (StatusSync)
        {
            _latestStatus = statusText;
            running = _isServiceRunning;
        }

        // Si aún no ha corrido OnStartCommand, _latestStatus ya quedó guardado y se mostrará al iniciar
        if (!running)
            return;

        try
        {
            EnsureNotificationChannel(context);
            Notification notification = BuildNotification(context, statusText);
            NotificationManagerCompat.From(context).Notify(NotificationId, notification);
            System.Diagnostics.Debug.WriteLine($"[ItdlForegroundService] Notificación actualizada: {statusText}");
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