namespace SICOTAM.Models;

public sealed record TacticalNode(
    string NameCpa,
    byte[] IdTactico,
    string IpRadio,
    string IpHost,
    string Role,
    byte[] MissionKey,
    byte[] P2pKey,
    string IpWan = "",
    string ModoComns = "RF");