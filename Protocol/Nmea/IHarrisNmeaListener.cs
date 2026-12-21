using SICOTAM.Models;

namespace SICOTAM.Protocol.Nmea;

public interface IHarrisNmeaListener : IDisposable
{
    event Action<TacticalNode, HarrisNmeaFix>? PositionDecoded;

    bool IsListening { get; }
    int ListeningPort { get; }

    Task<bool> StartAsync(CancellationToken cancellationToken = default);
    void Stop();
}