namespace SICOTAM.Protocol;

public enum ItdlLinkMode
{
    Rf,
    Wan,
    RfWan
}

public sealed class ItdlNetworkOptions
{
    public string MulticastAddress { get; set; } = ItdlConstants.DefaultMulticastAddress;
    public int Port { get; set; } = ItdlConstants.DefaultRfPort;
    public int WanPort { get; set; } = ItdlConstants.DefaultWanPort;
    public int MulticastTtl { get; set; } = ItdlConstants.DefaultMulticastTtl;
    public int HeartbeatIntervalMs { get; set; } = ItdlConstants.DefaultHeartbeatIntervalMs;
    public int PresenceTimeoutSeconds { get; set; } = ItdlConstants.DefaultPresenceTimeoutSeconds;
    public int HarrisNmeaPort { get; set; } = ItdlConstants.DefaultHarrisNmeaPort;
    public ItdlLinkMode ActiveLinkMode { get; set; } = ItdlLinkMode.Rf;
    public int SelectedWanHubIndex { get; set; } = 1;
}
