using Android.Content;
using SICOTAM.Services;

namespace SICOTAM.Platforms.Android;

public sealed class AndroidItdlBackgroundService : IItdlBackgroundService
{
    private volatile bool _isStartRequested;

    public event Action? StopRequested;

    public event Action? TaskRemoved;

    public bool IsRunning => ItdlForegroundService.IsServiceRunning;

    public AndroidItdlBackgroundService()
    {
        ItdlForegroundService.TaskRemoved += OnServiceTaskRemoved;
    }

    public void Start(string? initialStatus = null)
    {
        var context = global::Android.App.Application.Context;
        string status = string.IsNullOrWhiteSpace(initialStatus)
            ? "Enlace táctico ITDL activo"
            : initialStatus;

        _isStartRequested = true;

        bool alreadyRunning = ItdlForegroundService.PrepareStartStatus(status);
        if (alreadyRunning)
        {
            ItdlForegroundService.PromoteLocationTypeIfNeeded(context);
            ItdlForegroundService.UpdateNotification(context, status);
            return;
        }

        try
        {
            using var intent = new Intent(context, typeof(ItdlForegroundService));
            intent.SetAction(ItdlForegroundService.ActionStart);
            intent.PutExtra(ItdlForegroundService.ExtraStatus, status);

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                context.StartForegroundService(intent);
            }
            else
            {
                context.StartService(intent);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidItdlBackgroundService] Error iniciando servicio: {ex.Message}");
        }
    }

    public void UpdateStatus(string statusText)
    {
        if (!_isStartRequested || string.IsNullOrWhiteSpace(statusText))
            return;

        var context = global::Android.App.Application.Context;
        ItdlForegroundService.UpdateNotification(context, statusText);
    }

    public void Stop()
    {
        _isStartRequested = false;

        try
        {
            var context = global::Android.App.Application.Context;
            using var intent = new Intent(context, typeof(ItdlForegroundService));
            context.StopService(intent);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AndroidItdlBackgroundService] Error deteniendo servicio: {ex.Message}");
        }
    }

    private void OnServiceTaskRemoved()
    {
        _isStartRequested = false;
        TaskRemoved?.Invoke();
    }
}