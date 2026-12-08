using SICOTAM.Models;

namespace SICOTAM.Protocol;

public sealed record PlanComnsLoadResult(
    bool Success,
    IReadOnlyList<TacticalNode> Nodes,
    string FolioSanitizado,
    string AlgorithmName,
    string? ErrorMessage = null);

public interface IPlanComnsLoader
{
    Task<PlanComnsLoadResult> LoadFromCsvAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default);
}