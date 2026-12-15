namespace SICOTAM.Services;

public interface ITacticalLogService
{
    event Action<string>? EntryAdded;
    event Action? Cleared;

    int Count { get; }
    IReadOnlyList<string> GetSnapshot();
    void Log(string category, string message);
    void Clear();
    string BuildExportText(string folio);
}