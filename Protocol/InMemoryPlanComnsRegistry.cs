using System.Security.Cryptography;
using SICOTAM.Models;

namespace SICOTAM.Protocol;

public sealed class InMemoryPlanComnsRegistry : IPlanComnsRegistry
{
    private sealed record PlanSnapshot(
        Dictionary<string, TacticalNode> NodesByIp,
        string Folio,
        string Algorithm,
        string FileName);

    private PlanSnapshot _snapshot = CreateEmptySnapshot();

    public event Action<int>? PlanUpdated;

    public bool IsPlanLoaded => Volatile.Read(ref _snapshot).NodesByIp.Count > 0;
    public string ActiveFolio => Volatile.Read(ref _snapshot).Folio;
    public string ActiveAlgorithm => Volatile.Read(ref _snapshot).Algorithm;
    public string ActivePlanFileName => Volatile.Read(ref _snapshot).FileName;
    public int NodeCount => Volatile.Read(ref _snapshot).NodesByIp.Count;

    public bool LoadNodes(IEnumerable<TacticalNode> nodes) =>
        CommitNodes(nodes, string.Empty, string.Empty, string.Empty);

    public bool LoadPlan(PlanComnsLoadResult loadResult, string fileName)
    {
        if (loadResult is null || !loadResult.Success)
            return false;

        return CommitNodes(
            loadResult.Nodes,
            loadResult.FolioSanitizado,
            loadResult.AlgorithmName,
            string.IsNullOrWhiteSpace(fileName) ? "Plan CSV" : fileName.Trim());
    }

    public void ClearPlan()
    {
        PlanSnapshot previous = Interlocked.Exchange(ref _snapshot, CreateEmptySnapshot());
        ZeroizeSnapshot(previous);
        PlanUpdated?.Invoke(0);
    }

    private bool CommitNodes(
        IEnumerable<TacticalNode> nodes,
        string folio,
        string algorithm,
        string fileName)
    {
        if (nodes is null)
            return false;

        var nextMap = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.IpHost))
                continue;

            nextMap.TryAdd(node.IpHost.Trim(), node);
        }

        if (nextMap.Count == 0)
            return false;

        var nextSnapshot = new PlanSnapshot(nextMap, folio, algorithm, fileName);
        PlanSnapshot previous = Interlocked.Exchange(ref _snapshot, nextSnapshot);
        ZeroizeSnapshot(previous);
        PlanUpdated?.Invoke(nextMap.Count);
        return true;
    }

    public IReadOnlyCollection<TacticalNode> GetAllNodes() =>
        Volatile.Read(ref _snapshot).NodesByIp.Values.ToArray();

    public byte[]? GetActiveMissionKey()
    {
        foreach (var node in Volatile.Read(ref _snapshot).NodesByIp.Values)
        {
            if (node.MissionKey is { Length: ItdlConstants.KeySizeBytes })
                return node.MissionKey;
        }

        return null;
    }

    public byte[]? GetMissionKeyForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIp.TryGetValue(ipHost.Trim(), out var node)
            ? node.MissionKey
            : null;
    }

    public byte[]? GetP2pKeyForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIp.TryGetValue(ipHost.Trim(), out var node)
            ? node.P2pKey
            : null;
    }

    public byte[]? GetIdTacticoForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIp.TryGetValue(ipHost.Trim(), out var node)
            ? node.IdTactico
            : null;
    }

    public string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico)
    {
        if (idTactico.IsEmpty)
            return "DESCONOCIDO";

        foreach (var node in Volatile.Read(ref _snapshot).NodesByIp.Values)
        {
            if (node.IdTactico.AsSpan().SequenceEqual(idTactico))
                return node.NameCpa;
        }

        return "DESCONOCIDO";
    }

    private static PlanSnapshot CreateEmptySnapshot() =>
        new(new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            string.Empty,
            string.Empty,
            string.Empty);

    private static void ZeroizeSnapshot(PlanSnapshot snapshot)
    {
        var clearedBuffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var node in snapshot.NodesByIp.Values)
        {
            if (node.MissionKey is { Length: > 0 } mk && clearedBuffers.Add(mk))
                CryptographicOperations.ZeroMemory(mk);

            if (node.P2pKey is { Length: > 0 } p2p && clearedBuffers.Add(p2p))
                CryptographicOperations.ZeroMemory(p2p);
        }
    }
}