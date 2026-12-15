using System.Text;

namespace SICOTAM.Services;

public sealed class InMemoryTacticalLogService : ITacticalLogService
{
    private const int MaxEntries = 1000;
    private readonly object _sync = new();
    private readonly LinkedList<string> _entries = new();

    public event Action<string>? EntryAdded;
    public event Action? Cleared;

    public int Count
    {
        get
        {
            lock (_sync)
                return _entries.Count;
        }
    }

    public IReadOnlyList<string> GetSnapshot()
    {
        lock (_sync)
            return _entries.ToArray();
    }

    public void Log(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        string tag = string.IsNullOrWhiteSpace(category) ? "SYS" : category.Trim().ToUpperInvariant();
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{tag}] {message.Trim()}";

        lock (_sync)
        {
            _entries.AddLast(line);
            while (_entries.Count > MaxEntries)
            {
                _entries.RemoveFirst();
            }
        }

        EntryAdded?.Invoke(line);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }

        Cleared?.Invoke();
    }

    public string BuildExportText(string folio)
    {
        IReadOnlyList<string> snapshot = GetSnapshot();
        var sb = new StringBuilder();
        sb.AppendLine("========================================");
        sb.AppendLine("SICOTAM - LOG OPERATIVO DE SESION (RAM)");
        sb.AppendLine($"FOLIO: {(string.IsNullOrWhiteSpace(folio) ? "SIN_FOLIO" : folio)}");
        sb.AppendLine($"GENERADO: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"ENTRADAS: {snapshot.Count}");
        sb.AppendLine("========================================");
        sb.AppendLine();

        foreach (string entry in snapshot)
        {
            sb.AppendLine(entry);
        }

        return sb.ToString();
    }
}