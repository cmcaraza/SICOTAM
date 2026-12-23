using SICOTAM.Models;

namespace SICOTAM.Services;

public sealed record OfflineMapImportResult(
    bool Success,
    bool Cancelled,
    string Message,
    OfflineMapInfo? MapInfo = null);

public interface IOfflineMapStorageService
{
    string MapsDirectory { get; }
    string? ActiveMapFileName { get; }
    bool IsOsmFallbackEnabled { get; set; }

    IReadOnlyList<OfflineMapInfo> GetAvailableMaps();
    OfflineMapInfo? GetActiveMap();
    void SetActiveMap(string? fileName);
    bool DeleteMap(string fileName);
    Task<OfflineMapImportResult> ImportMbTilesAsync(CancellationToken cancellationToken = default);
}