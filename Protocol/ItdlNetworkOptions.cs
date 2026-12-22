namespace SICOTAM.Protocol;

public sealed class ItdlNetworkOptions
{
    public string MulticastAddress { get; set; } = "239.168.20.2";
    public int Port { get; set; } = 5005;
    public int MulticastTtl { get; set; } = 32;
    public int HeartbeatIntervalMs { get; set; } = 1000;
    public int HarrisNmeaPort { get; set; } = 10011;
}