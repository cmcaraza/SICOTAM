namespace SICOTAM.Services;

public interface IItdlBackgroundService
{

    /// <summary>
    /// Se dispara cuando el sistema operativo solicita detener el enlace
    /// (por ejemplo, al cerrar la aplicación desde Recientes en Android).
    /// </summary>
    event Action? StopRequested;

    /// <summary>
    /// Indica si el servicio de ejecución persistente en segundo plano está activo.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Inicia el servicio en primer plano (Foreground Service en Android) para evitar
    /// que el sistema operativo suspenda el socket ITDL con la pantalla apagada.
    /// </summary>
    /// <param name="initialStatus">Texto inicial opcional para la notificación táctica.</param>
    void Start(string? initialStatus = null);

    /// <summary>
    /// Actualiza el mensaje de estado visible en la notificación persistente del enlace.
    /// </summary>
    void UpdateStatus(string statusText);

    /// <summary>
    /// Detiene el servicio persistente y libera los recursos asociados.
    /// </summary>
    void Stop();

    event Action? TaskRemoved;
}