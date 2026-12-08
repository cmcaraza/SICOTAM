using SICOTAM.Models;

namespace SICOTAM.Protocol;

public sealed class InMemoryPlanComnsRegistry : IPlanComnsRegistry
{
    private Dictionary<string, TacticalNode> _nodesByIp = new(StringComparer.OrdinalIgnoreCase);

    public event Action<int>? PlanUpdated;

    public bool LoadNodes(IEnumerable<TacticalNode> nodes)
    {
        if (nodes is null)
            return false;

        var next = new Dictionary<string, TacticalNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.IpHost))
                continue;

            next.TryAdd(node.IpHost.Trim(), node);
        }

        if (next.Count == 0)
            return false;

        Interlocked.Exchange(ref _nodesByIp, next);
        PlanUpdated?.Invoke(next.Count);
        return true;
    }

    public IReadOnlyCollection<TacticalNode> GetAllNodes() =>
        Volatile.Read(ref _nodesByIp).Values.ToArray();

    public byte[]? GetMissionKeyForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _nodesByIp).TryGetValue(ipHost.Trim(), out var node)
            ? node.MissionKey
            : null;
    }

    public byte[]? GetP2pKeyForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _nodesByIp).TryGetValue(ipHost.Trim(), out var node)
            ? node.P2pKey
            : null;
    }

    public byte[]? GetIdTacticoForIp(string ipHost)
    {
        if (string.IsNullOrWhiteSpace(ipHost))
            return null;

        return Volatile.Read(ref _nodesByIp).TryGetValue(ipHost.Trim(), out var node)
            ? node.IdTactico
            : null;
    }

    public string GetNameCpaByIdTactico(ReadOnlySpan<byte> idTactico)
    {
        if (idTactico.IsEmpty)
            return "DESCONOCIDO";

        foreach (var node in Volatile.Read(ref _nodesByIp).Values)
        {
            if (node.IdTactico.AsSpan().SequenceEqual(idTactico))
                return node.NameCpa;
        }

        return "DESCONOCIDO";
    }
}