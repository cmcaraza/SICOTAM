using System.Net;

namespace SICOTAM.Protocol;

public interface IItdlNetworkTransport : IDisposable
{
    event Action<byte[], string>? DatagramReceived;
    event Action<string>? TransportError;

    bool IsRunning { get; }
    IPAddress? LocalInterfaceIp { get; }

    IReadOnlyList<IPAddress> GetAvailableIpv4Addresses();
    Task<bool> StartAsync(IPAddress localInterfaceIp, CancellationToken cancellationToken = default);
    void Stop();
    Task<bool> SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default);
}