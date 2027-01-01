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
    event Action<bool, string?>? CotHeartbeatAlertChanged; // (isLost, alertMessage)
    event Action<bool, string?>? DualGatewayAlertChanged { add { } remove { } } // (isDetected, alertMessage)

    bool IsRunning { get; }
    bool IsRfRunning => IsRunning && ActiveLinkMode != ItdlLinkMode.Wan;
    bool IsWanRunning => IsRunning && ActiveLinkMode != ItdlLinkMode.Rf;
    bool IsGatewayActive => ActiveLinkMode == ItdlLinkMode.RfWan && IsRfRunning && IsWanRunning;
    bool IsDualGatewayDetected => false;
    string? DualGatewayAlertMessage => null;
    bool IsBftTransmitting { get; }
    ItdlLinkMode ActiveLinkMode { get; }
    int ActiveWanHubIndex { get; }
    string? ActiveCotName { get; }
    string? ActiveCotIpWan { get; }
    bool IsCotHeartbeatLost { get; }

    string? LocalIpHost { get; }
    string? LocalIpWan { get; }
    string? LocalActiveIp { get; }
    string? LocalNameCpa { get; }
    byte[]? LocalIdTactico { get; }

    IReadOnlyList<ActiveNodeState> GetOnlineNodesSnapshot();
    void SetBftTransmitting(bool isTransmitting);

    Task<bool> StartAsync(CancellationToken cancellationToken = default);
    void Stop();
    Task<bool> SetLinkModeAsync(ItdlLinkMode mode, CancellationToken cancellationToken = default);
    Task<bool> SetWanHubAsync(int hubIndex, CancellationToken cancellationToken = default);

    Task<bool> SendHeartbeatAsync(CancellationToken cancellationToken = default);
    Task<bool> SendChatAsync(string text, CancellationToken cancellationToken = default);

    Task<bool> SendTrackAsync(TacticalTrack track, CancellationToken cancellationToken = default);
    Task<bool> SendPoiAsync(PointOfInterest poi, CancellationToken cancellationToken = default);
    Task<bool> SendAoiAsync(AreaOfInterest aoi, CancellationToken cancellationToken = default);

    Task<bool> SendBftPositionAsync(TacticalTrack track, CancellationToken cancellationToken = default);
}
