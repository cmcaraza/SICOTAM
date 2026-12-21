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
    byte[]? GetMissionKeyForIp(string ipHost);
    byte[]? GetP2pKeyForIp(string ipHost);
    byte[]? GetIdTacticoForIp(string ipHost);
    string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico);
    byte[]? GetActiveMissionKey();
    void ClearPlan();

    TacticalNode? GetNodeByNameCpa(string nameCpa);
    TacticalNode? GetNodeByIpRadio(string ipRadio);
    bool IsAuthorizedRadioIp(string ipRadio);

}