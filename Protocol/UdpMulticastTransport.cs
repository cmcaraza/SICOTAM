using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SICOTAM.Services;

namespace SICOTAM.Protocol;

public sealed class UdpMulticastTransport : IItdlNetworkTransport
{
    private readonly ItdlNetworkOptions _options;
    private readonly IMulticastLockService _multicastLock;
    private readonly IWifiNetworkMonitorService _wifiMonitor;
    private readonly object _sync = new();

    private UdpClient? _udpClient;
    private IPEndPoint? _multicastEndPoint;
    private IPAddress? _multicastAddress;
    private CancellationTokenSource? _receiveCts;

    public event Action<byte[], string>? DatagramReceived;
    public event Action<string>? TransportError;

    public bool IsRunning { get; private set; }
    public IPAddress? LocalInterfaceIp { get; private set; }

    public UdpMulticastTransport(
        ItdlNetworkOptions options,
        IMulticastLockService multicastLock,
        IWifiNetworkMonitorService wifiMonitor)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _multicastLock = multicastLock ?? throw new ArgumentNullException(nameof(multicastLock));
        _wifiMonitor = wifiMonitor ?? throw new ArgumentNullException(nameof(wifiMonitor));
    }

    public IReadOnlyList<IPAddress> GetAvailableIpv4Addresses()
    {
        var results = new List<IPAddress>();

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    byte[] bytes = uni.Address.GetAddressBytes();
                    // Descartar loopback y link-local (169.254.x.x)
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                        continue;

                    results.Add(uni.Address);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UDP Transport] Error enumerando interfaces: {ex.Message}");
        }

        return results;
    }

    public Task<bool> StartAsync(IPAddress localInterfaceIp, CancellationToken cancellationToken = default)
    {
        if (localInterfaceIp is null || localInterfaceIp.AddressFamily != AddressFamily.InterNetwork)
        {
            TransportError?.Invoke("La dirección IPv4 local es inválida.");
            return Task.FromResult(false);
        }

        lock (_sync)
        {
            if (IsRunning)
                StopInternal();

            try
            {
                _multicastAddress = IPAddress.Parse(_options.MulticastAddress);
                _multicastEndPoint = new IPEndPoint(_multicastAddress, _options.Port);

                _multicastLock.Acquire();

                var client = new UdpClient(AddressFamily.InterNetwork);
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                if (OperatingSystem.IsWindows())
                {
                    client.ExclusiveAddressUse = false;
                }

                // Amarrar este socket individualmente al adaptador Wi-Fi táctico ANTES de Bind/Join
                bool boundToWifi = _wifiMonitor.TryBindSocketToWifi(client.Client);
                if (!boundToWifi)
                {
                    System.Diagnostics.Debug.WriteLine("[UDP Transport] Advertencia: no se pudo amarrar el socket individualmente a Wi-Fi.");
                }

                // Escucha en 0.0.0.0:5005 para recibir paquetes Multicast entrantes en Android/Linux
                client.Client.Bind(new IPEndPoint(IPAddress.Any, _options.Port));

                // Forzar salida Multicast estrictamente por la interfaz táctica Wi-Fi/Ethernet
                client.Client.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.MulticastInterface,
                    localInterfaceIp.GetAddressBytes());

                // TTL = 32 para atravesar routers y radios Harris Falcon III
                client.Client.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.MulticastTimeToLive,
                    _options.MulticastTtl);

                client.MulticastLoopback = false;
                client.JoinMulticastGroup(_multicastAddress, localInterfaceIp);

                _udpClient = client;
                LocalInterfaceIp = localInterfaceIp;
                _receiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                IsRunning = true;

                _ = Task.Run(() => ReceiveLoopAsync(client, _receiveCts.Token));

                System.Diagnostics.Debug.WriteLine(
                    $"[UDP Transport] Socket ITDL activo en {localInterfaceIp} -> {_options.MulticastAddress}:{_options.Port} (TTL={_options.MulticastTtl})");
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                StopInternal();
                string msg = $"Fallo al abrir socket UDP Multicast: {ex.Message}";
                System.Diagnostics.Debug.WriteLine($"[UDP Transport] {msg}");
                TransportError?.Invoke(msg);
                return Task.FromResult(false);
            }
        }
    }

    public async Task<bool> SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        UdpClient? client;
        IPEndPoint? target;

        lock (_sync)
        {
            if (!IsRunning || _udpClient is null || _multicastEndPoint is null)
                return false;

            client = _udpClient;
            target = _multicastEndPoint;
        }

        if (frame.IsEmpty)
            return false;

        try
        {
            int sent = await client.SendAsync(frame, target, cancellationToken).ConfigureAwait(false);
            return sent == frame.Length;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (SocketException ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[UDP Transport] Error enviando datagrama ({ex.SocketErrorCode}) desde {LocalInterfaceIp} hacia {target}: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UDP Transport] Error enviando datagrama: {ex.Message}");
            return false;
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0)
                    continue;

                string senderIp = result.RemoteEndPoint.Address.MapToIPv4().ToString();
                DatagramReceived?.Invoke(result.Buffer, senderIp);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine($"[UDP Transport] Socket cerrado: {ex.Message}");
                break;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UDP Transport] Error en ReceiveLoop: {ex.Message}");
                TransportError?.Invoke($"Error de recepción UDP: {ex.Message}");
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        IsRunning = false;

        try { _receiveCts?.Cancel(); } catch { }
        try { _receiveCts?.Dispose(); } catch { }
        _receiveCts = null;

        if (_udpClient is not null)
        {
            try
            {
                if (_multicastAddress is not null)
                    _udpClient.DropMulticastGroup(_multicastAddress);
            }
            catch { }

            try { _udpClient.Close(); } catch { }
            try { _udpClient.Dispose(); } catch { }
            _udpClient = null;
        }

        LocalInterfaceIp = null;
        _multicastLock.Release();
    }

    public void Dispose()
    {
        Stop();
    }
}