namespace SICOTAM.Services;

public interface IWifiNetworkMonitorService : IDisposable
{
    /// <summary>
    /// Se dispara cuando la interfaz Wi-Fi está lista y enlazada.
    /// El parámetro booleano indica si debe forzarse la recreación del socket.
    /// </summary>
    event Action<bool>? WifiReady;

    /// <summary>
    /// Se dispara cuando la conexión Wi-Fi se apaga o se pierde.
    /// </summary>
    event Action? WifiLost;

    bool IsWifiBound { get; }

    void StartMonitoring();
    void StopMonitoring();
}