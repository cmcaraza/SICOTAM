namespace SICOTAM.Services;

public sealed class NoOpItdlBackgroundService : IItdlBackgroundService
{

    public event Action? StopRequested
    {
        add { }
        remove { }
    }

    public bool IsRunning { get; private set; }

    public void Start(string? initialStatus = null)
    {
        IsRunning = true;
        System.Diagnostics.Debug.WriteLine(
            $"[ItdlBackgroundService-NoOp] Iniciado. Estado: {initialStatus ?? "Activo"}");
    }

    public void UpdateStatus(string statusText)
    {
        if (!IsRunning)
            return;

        System.Diagnostics.Debug.WriteLine($"[ItdlBackgroundService-NoOp] Estado: {statusText}");
    }

    public void Stop()
    {
        if (!IsRunning)
            return;

        IsRunning = false;
        System.Diagnostics.Debug.WriteLine("[ItdlBackgroundService-NoOp] Detenido.");
    }

    public event Action? TaskRemoved { add { } remove { } }
}