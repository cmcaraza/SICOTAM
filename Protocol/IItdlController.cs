using Itzamna.Itdl;

namespace SICOTAM.Protocol;

public interface IItdlController : IDisposable
{
    event Action<string>? StatusChanged;
    event Action<string, string, byte[]>? HeartbeatReceived; // (nameCpa, senderIp, idTactico)
    event Action<IReadOnlyList<ActiveNodeState>>? OnlineNodesChanged;
    event Action<string, string, TacticalChat>? ChatReceived; // (nameCpa, senderIp, chat)
    event Action<TacticalTrack, string>? TrackReceived;
    event Action<PointOfInterest, string>? PoiReceived;
    event Action<AreaOfInterest, string>? AoiReceived;
    event Action<string, TacticalChat>? ChatSent;

    bool IsRunning { get; }
    bool IsBftTransmitting { get; }
    string? LocalIpHost { get; }
    string? LocalNameCpa { get; }

    IReadOnlyList<ActiveNodeState> GetOnlineNodesSnapshot();
    void SetBftTransmitting(bool isTransmitting);

    Task<bool> StartAsync(CancellationToken cancellationToken = default);
    void Stop();
    Task<bool> SendHeartbeatAsync(CancellationToken cancellationToken = default);
    Task<bool> SendChatAsync(string text, CancellationToken cancellationToken = default);

    Task<bool> SendTrackAsync(TacticalTrack track, CancellationToken cancellationToken = default);
    Task<bool> SendPoiAsync(PointOfInterest poi, CancellationToken cancellationToken = default);
    Task<bool> SendAoiAsync(AreaOfInterest aoi, CancellationToken cancellationToken = default);

    Task<bool> SendBftPositionAsync(TacticalTrack track, CancellationToken cancellationToken = default);
}