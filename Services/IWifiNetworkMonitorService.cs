using System.Net.Sockets;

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

    /// <summary>
    /// Amarra un socket individual a la interfaz Wi-Fi táctica sin afectar
    /// el resto del proceso (permite coexistir con 4G/5G y Tailscale).
    /// </summary>
    bool TryBindSocketToWifi(Socket socket);
}