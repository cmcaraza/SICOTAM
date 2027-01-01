using System.Net;
using System.Net.Sockets;

namespace SICOTAM.Protocol;

public interface IItdlWanTransport : IDisposable
{
    event Action<byte[], string>? DatagramReceived;
    event Action<string>? TransportError;

    bool IsRunning { get; }
    IPAddress? LocalWanIp { get; }
    IPEndPoint? RemoteCotEndPoint { get; }

    Task<bool> StartAsync(
        IPAddress localWanIp,
        IPAddress cotTargetIp,
        int wanPort,
        CancellationToken cancellationToken = default);

    bool UpdateTargetCot(IPAddress cotTargetIp, int wanPort);
    void Stop();
    Task<bool> SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default);
}

public sealed class UdpWanUnicastTransport : IItdlWanTransport
{
    private readonly object _sync = new();

    private UdpClient? _udpClient;
    private IPEndPoint? _remoteCotEndPoint;
    private CancellationTokenSource? _receiveCts;

    public event Action<byte[], string>? DatagramReceived;
    public event Action<string>? TransportError;

    public bool IsRunning { get; private set; }
    public IPAddress? LocalWanIp { get; private set; }
    public IPEndPoint? RemoteCotEndPoint
    {
        get
        {
            lock (_sync)
            {
                return _remoteCotEndPoint;
            }
        }
    }

    public Task<bool> StartAsync(
        IPAddress localWanIp,
        IPAddress cotTargetIp,
        int wanPort,
        CancellationToken cancellationToken = default)
    {
        if (localWanIp is null || localWanIp.AddressFamily != AddressFamily.InterNetwork)
        {
            TransportError?.Invoke("La dirección IPv4 WAN local (Tailscale) es inválida.");
            return Task.FromResult(false);
        }

        if (cotTargetIp is null || cotTargetIp.AddressFamily != AddressFamily.InterNetwork)
        {
            TransportError?.Invoke("La dirección IPv4 WAN del COT destino es inválida.");
            return Task.FromResult(false);
        }

        if (wanPort < ItdlConstants.MinUdpPort || wanPort > ItdlConstants.MaxUdpPort)
        {
            TransportError?.Invoke($"Puerto WAN UDP inválido ({wanPort}).");
            return Task.FromResult(false);
        }

        lock (_sync)
        {
            if (IsRunning)
                StopInternal();

            try
            {
                var client = new UdpClient(AddressFamily.InterNetwork);
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                if (OperatingSystem.IsWindows())
                {
                    client.ExclusiveAddressUse = false;
                }

                // Nota Android VPN: NO se amarra a Wi-Fi (a diferencia de :5005) ni se invoca vpn.BindSocket
                // (que puede devolver EPERM por UID de Tailscale); el kernel enruta 100.64.0.0/10 por tun0.
                client.Client.Bind(new IPEndPoint(IPAddress.Any, wanPort));

                _udpClient = client;
                LocalWanIp = localWanIp;
                _remoteCotEndPoint = new IPEndPoint(cotTargetIp, wanPort);
                _receiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                IsRunning = true;

                _ = Task.Run(() => ReceiveLoopAsync(client, _receiveCts.Token));

                System.Diagnostics.Debug.WriteLine(
                    $"[UDP WAN Transport] Socket ITDL WAN activo en {localWanIp}:{wanPort} -> COT {_remoteCotEndPoint}");
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                StopInternal();
                string msg = $"Fallo al abrir socket UDP WAN :{wanPort}: {ex.Message}";
                System.Diagnostics.Debug.WriteLine($"[UDP WAN Transport] {msg}");
                TransportError?.Invoke(msg);
                return Task.FromResult(false);
            }
        }
    }

    public bool UpdateTargetCot(IPAddress cotTargetIp, int wanPort)
    {
        if (cotTargetIp is null || cotTargetIp.AddressFamily != AddressFamily.InterNetwork)
            return false;

        if (wanPort < ItdlConstants.MinUdpPort || wanPort > ItdlConstants.MaxUdpPort)
            return false;

        lock (_sync)
        {
            _remoteCotEndPoint = new IPEndPoint(cotTargetIp, wanPort);
            return true;
        }
    }

    public async Task<bool> SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        UdpClient? client;
        IPEndPoint? target;

        lock (_sync)
        {
            if (!IsRunning || _udpClient is null || _remoteCotEndPoint is null)
                return false;

            client = _udpClient;
            target = _remoteCotEndPoint;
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
                $"[UDP WAN Transport] Error enviando datagrama ({ex.SocketErrorCode}) hacia {target}: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UDP WAN Transport] Error enviando datagrama: {ex.Message}");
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
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UDP WAN Transport] Error en ReceiveLoop: {ex.Message}");
                TransportError?.Invoke($"Error de recepción UDP WAN: {ex.Message}");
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
            try { _udpClient.Close(); } catch { }
            try { _udpClient.Dispose(); } catch { }
            _udpClient = null;
        }

        LocalWanIp = null;
        _remoteCotEndPoint = null;
    }

    public void Dispose() => Stop();
}
