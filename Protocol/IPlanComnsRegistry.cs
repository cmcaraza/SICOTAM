using SICOTAM.Models;

namespace SICOTAM.Protocol;

public interface IPlanComnsRegistry
{
    event Action<int>? PlanUpdated;

    bool IsPlanLoaded { get; }
    string ActiveFolio { get; }
    string ActiveAlgorithm { get; }
    string ActivePlanFileName { get; }
    int NodeCount { get; }

    bool LoadNodes(IEnumerable<TacticalNode> nodes);
    bool LoadPlan(PlanComnsLoadResult loadResult, string fileName);
    IReadOnlyCollection<TacticalNode> GetAllNodes();

    // Mapa 1: índice exclusivo RF (ip_host)
    TacticalNode? GetNodeByIpHost(string ipHost);
    byte[]? GetMissionKeyForIp(string ipHost);
    byte[]? GetP2pKeyForIp(string ipHost);
    byte[]? GetIdTacticoForIp(string ipHost);

    // Mapa 2: índice exclusivo WAN (ip_wan)
    TacticalNode? GetNodeByIpWan(string ipWan);
    byte[]? GetMissionKeyForWanIp(string ipWan);
    byte[]? GetIdTacticoForWanIp(string ipWan);
    TacticalNode? GetWanHubNode(int hubIndex);

    // Mapa 3: índice O(1) por id_tactico (32 bytes / hex)
    TacticalNode? GetNodeByIdTactico(ReadOnlySpan<byte> idTactico);
    TacticalNode? GetNodeByIdTacticoHex(string idTacticoHex);
    string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico);

    byte[]? GetActiveMissionKey();
    void ClearPlan();

    TacticalNode? GetNodeByNameCpa(string nameCpa);
    TacticalNode? GetNodeByIpRadio(string ipRadio);
    bool IsAuthorizedRadioIp(string ipRadio);

}