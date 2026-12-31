using Itzamna.Itdl;

namespace SICOTAM.Protocol;

/// <summary>
/// Estado en RAM de un nodo remoto activo indexado por id_tactico (hex de 32 bytes).
/// </summary>
public sealed record ActiveNodeState(
    string IdTacticoHex,
    string NameCpa,
    string Role,
    string LastIp,
    int StatusCode,
    DateTime LastSeenUtc)
{
    public bool HasFlag(NodeStatusFlag flag) => (StatusCode & (int)flag) != 0;

    public bool IsOnline => HasFlag(NodeStatusFlag.NodeStatusOnline);
    public bool IsRfActive => HasFlag(NodeStatusFlag.NodeStatusRf);
    public bool IsWanActive => HasFlag(NodeStatusFlag.NodeStatusWan);
    public bool IsGateway => HasFlag(NodeStatusFlag.NodeStatusGateway);
    public bool IsWanHub => HasFlag(NodeStatusFlag.NodeStatusWanHub);
    public bool IsBftTransmitting => HasFlag(NodeStatusFlag.NodeStatusBftTx);
}
