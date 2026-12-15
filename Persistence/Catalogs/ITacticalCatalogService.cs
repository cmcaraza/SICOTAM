namespace SICOTAM.Persistence.Catalogs;

public interface ITacticalCatalogService
{
    bool IsInitialized { get; }
    bool ParityVerified { get; }

    Task InitializeAsync();

    // Generador exacto equivalente a UNHEX(SHA2(UPPER(TRIM(texto)), 256))
    bool TryComputeHash(
        TacticalCatalogType catalogType,
        string rawDescription,
        out string normalizedDescription,
        out byte[] hashBytes,
        out string hashHex,
        out string errorMessage);

    // Resolución O(1) en RAM
    bool TryResolve(TacticalCatalogType catalogType, ReadOnlySpan<byte> hashBytes, out TacticalCatalogItem? item);
    bool TryResolveByHex(TacticalCatalogType catalogType, string hashHex, out TacticalCatalogItem? item);
    IReadOnlyList<TacticalCatalogItem> GetItems(TacticalCatalogType catalogType);

    // Hash fijo de fuente "ITDL" para normalización RX y envío TX
    byte[] GetItdlSourceHash();

    // Política B (fail-closed): validación doctrinal estricta para RX ITDL
    bool TryValidateTrackCatalogs(
        ReadOnlySpan<byte> dimBatHash,
        ReadOnlySpan<byte> identityHash,
        ReadOnlySpan<byte> classHash,
        out ResolvedTrackCatalogs? resolved);

    bool TryValidatePoiCatalogs(
        ReadOnlySpan<byte> poiClassHash,
        out TacticalCatalogItem? poiClass);

    bool TryValidateAoiCatalogs(
        ReadOnlySpan<byte> aoiClassHash,
        ReadOnlySpan<byte> aoiTypeHash,
        out TacticalCatalogItem? aoiClass,
        out TacticalCatalogItem? aoiType);

    // Alta desde Configuraciones (persiste en catalogs.db y refresca RAM)
    Task<(bool Success, string Message, TacticalCatalogItem? Item)> AddCustomItemAsync(
        TacticalCatalogType catalogType,
        string rawDescription);
}