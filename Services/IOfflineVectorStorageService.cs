using SICOTAM.Models;

namespace SICOTAM.Services;

public sealed record OfflineVectorImportResult(
    bool Success,
    bool Cancelled,
    string Message,
    IReadOnlyList<OfflineVectorLayerInfo> ImportedLayers);

public interface IOfflineVectorStorageService
{
    string VectorsDirectory { get; }

    IReadOnlyList<OfflineVectorLayerInfo> GetAvailableLayers();
    IReadOnlySet<string> GetEnabledLayerKeys();
    void SetLayerEnabled(string layerKey, bool enabled);
    bool DeleteVectorFile(string fileName);
    Task<OfflineVectorImportResult> ImportVectorFileAsync(CancellationToken cancellationToken = default);
}