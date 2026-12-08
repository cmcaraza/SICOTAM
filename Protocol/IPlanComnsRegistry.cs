using SICOTAM.Models;

namespace SICOTAM.Protocol;

public interface IPlanComnsRegistry
{
    event Action<int>? PlanUpdated;

    bool LoadNodes(IEnumerable<TacticalNode> nodes);
    IReadOnlyCollection<TacticalNode> GetAllNodes();
    byte[]? GetMissionKeyForIp(string ipHost);
    byte[]? GetP2pKeyForIp(string ipHost);
    byte[]? GetIdTacticoForIp(string ipHost);
    string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico);
}