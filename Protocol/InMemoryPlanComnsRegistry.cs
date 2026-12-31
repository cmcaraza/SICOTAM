using System.Security.Cryptography;
using SICOTAM.Models;

namespace SICOTAM.Protocol;

public sealed class InMemoryPlanComnsRegistry : IPlanComnsRegistry
{
    private sealed record PlanSnapshot(
        Dictionary<string, TacticalNode> NodesByIpHost,
        Dictionary<string, TacticalNode> NodesByIpWan,
        Dictionary<string, TacticalNode> NodesByIdTacticoHex,
        Dictionary<string, TacticalNode> NodesByNameCpa,
        Dictionary<string, TacticalNode> NodesByIpRadio,
        string Folio,
        string Algorithm,
        string FileName);

    private PlanSnapshot _snapshot = CreateEmptySnapshot();

    public event Action<int>? PlanUpdated;

    public bool IsPlanLoaded => Volatile.Read(ref _snapshot).NodesByIpHost.Count > 0;
    public string ActiveFolio => Volatile.Read(ref _snapshot).Folio;
    public string ActiveAlgorithm => Volatile.Read(ref _snapshot).Algorithm;
    public string ActivePlanFileName => Volatile.Read(ref _snapshot).FileName;
    public int NodeCount => Volatile.Read(ref _snapshot).NodesByIpHost.Count;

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

        // Tres índices aislados por doctrina v2.0.0: RF (ip_host), WAN (ip_wan) e id_tactico (O(1))
        var nextByIpHost = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        var nextByIpWan = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        var nextByIdTacticoHex = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        var nextByNameCpa = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        var nextByIpRadio = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.IpHost))
                continue;

            nextByIpHost.TryAdd(node.IpHost.Trim(), node);

            if (!string.IsNullOrWhiteSpace(node.IpWan))
                nextByIpWan.TryAdd(node.IpWan.Trim(), node);

            if (node.IdTactico is { Length: > 0 })
                nextByIdTacticoHex.TryAdd(Convert.ToHexString(node.IdTactico), node);

            if (!string.IsNullOrWhiteSpace(node.NameCpa))
                nextByNameCpa.TryAdd(node.NameCpa.Trim(), node);

            if (!string.IsNullOrWhiteSpace(node.IpRadio))
                nextByIpRadio.TryAdd(node.IpRadio.Trim(), node);
        }

        if (nextByIpHost.Count == 0)
            return false;

        var nextSnapshot = new PlanSnapshot(
            nextByIpHost,
            nextByIpWan,
            nextByIdTacticoHex,
            nextByNameCpa,
            nextByIpRadio,
            folio,
            algorithm,
            fileName);

        PlanSnapshot previous = Interlocked.Exchange(ref _snapshot, nextSnapshot);
        ZeroizeSnapshot(previous);
        PlanUpdated?.Invoke(nextByIpHost.Count);
        return true;
    }

    public IReadOnlyCollection<TacticalNode> GetAllNodes() =>
        Volatile.Read(ref _snapshot).NodesByIpHost.Values.ToArray();

    public byte[]? GetActiveMissionKey()
    {
        foreach (var node in Volatile.Read(ref _snapshot).NodesByIpHost.Values)
        {
            if (node.MissionKey is { Length: ItdlConstants.KeySizeBytes })
                return node.MissionKey;
        }

        return null;
    }

    // ==================== MAPA 1: RF (ip_host) ====================

    public TacticalNode? GetNodeByIpHost(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIpHost.TryGetValue(ipHost.Trim(), out var node)
            ? node
            : null;
    }

    public byte[]? GetMissionKeyForIp(string ipHost) =>
        GetNodeByIpHost(ipHost)?.MissionKey;

    public byte[]? GetP2pKeyForIp(string ipHost) =>
        GetNodeByIpHost(ipHost)?.P2pKey;

    public byte[]? GetIdTacticoForIp(string ipHost) =>
        GetNodeByIpHost(ipHost)?.IdTactico;

    // ==================== MAPA 2: WAN (ip_wan) ====================

    public TacticalNode? GetNodeByIpWan(string ipWan)
    {
        if (string.IsNullOrWhiteSpace(ipWan))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIpWan.TryGetValue(ipWan.Trim(), out var node)
            ? node
            : null;
    }

    public byte[]? GetMissionKeyForWanIp(string ipWan) =>
        GetNodeByIpWan(ipWan)?.MissionKey;

    public byte[]? GetIdTacticoForWanIp(string ipWan) =>
        GetNodeByIpWan(ipWan)?.IdTactico;

    public TacticalNode? GetWanHubNode(int hubIndex)
    {
        string suffix = hubIndex == 2 ? "WAN_HUB_2" : "WAN_HUB_1";
        foreach (var node in Volatile.Read(ref _snapshot).NodesByIpWan.Values)
        {
            if (string.IsNullOrWhiteSpace(node.ModoComns))
                continue;

            string mode = node.ModoComns.Trim().ToUpperInvariant();
            if (mode == suffix || mode.EndsWith($"/{suffix}", StringComparison.Ordinal))
                return node;
        }

        return null;
    }

    // ==================== MAPA 3: id_tactico (O(1)) ====================

    public TacticalNode? GetNodeByIdTactico(ReadOnlySpan<byte> idTactico)
    {
        if (idTactico.IsEmpty)
            return null;

        string idHex = Convert.ToHexString(idTactico);
        return GetNodeByIdTacticoHex(idHex);
    }

    public TacticalNode? GetNodeByIdTacticoHex(string idTacticoHex)
    {
        if (string.IsNullOrWhiteSpace(idTacticoHex))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIdTacticoHex.TryGetValue(idTacticoHex.Trim(), out var node)
            ? node
            : null;
    }

    public string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico)
    {
        if (idTactico.IsEmpty)
            return "DESCONOCIDO";

        return GetNodeByIdTactico(idTactico)?.NameCpa ?? "DESCONOCIDO";
    }

    // ==================== ÍNDICES AUXILIARES HARRIS / CPA ====================

    public TacticalNode? GetNodeByNameCpa(string nameCpa)
    {
        if (string.IsNullOrWhiteSpace(nameCpa))
            return null;

        return Volatile.Read(ref _snapshot).NodesByNameCpa.TryGetValue(nameCpa.Trim(), out var node)
            ? node
            : null;
    }

    public TacticalNode? GetNodeByIpRadio(string ipRadio)
    {
        if (string.IsNullOrWhiteSpace(ipRadio))
            return null;

        return Volatile.Read(ref _snapshot).NodesByIpRadio.TryGetValue(ipRadio.Trim(), out var node)
            ? node
            : null;
    }

    public bool IsAuthorizedRadioIp(string ipRadio)
    {
        if (string.IsNullOrWhiteSpace(ipRadio))
            return false;

        return Volatile.Read(ref _snapshot).NodesByIpRadio.ContainsKey(ipRadio.Trim());
    }

    private static PlanSnapshot CreateEmptySnapshot() =>
        new(new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase),
            string.Empty,
            string.Empty,
            string.Empty);

    private static void ZeroizeSnapshot(PlanSnapshot snapshot)
    {
        var clearedBuffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var node in snapshot.NodesByIpHost.Values)
        {
            if (node.MissionKey is { Length: > 0 } mk && clearedBuffers.Add(mk))
                CryptographicOperations.ZeroMemory(mk);

            if (node.P2pKey is { Length: > 0 } p2p && clearedBuffers.Add(p2p))
                CryptographicOperations.ZeroMemory(p2p);
        }
    }
}