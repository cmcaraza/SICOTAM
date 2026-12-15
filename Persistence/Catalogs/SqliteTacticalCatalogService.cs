using System.Collections.Concurrent;
using System.Security.Cryptography;
using SICOTAM.Services;
using SQLite;

namespace SICOTAM.Persistence.Catalogs;

public sealed class SqliteTacticalCatalogService : ITacticalCatalogService
{
    private readonly ITacticalLogService _logService;
    private readonly SemaphoreSlim _initLock = new(1, 1);

    private readonly ConcurrentDictionary<string, TacticalCatalogItem> _cacheByCompositeKey =
        new(StringComparer.OrdinalIgnoreCase);

    private SQLiteAsyncConnection? _connection;
    private byte[] _itdlSourceHash = [];

    public bool IsInitialized { get; private set; }
    public bool ParityVerified { get; private set; }

    public SqliteTacticalCatalogService(ITacticalLogService logService)
    {
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
    }

    public async Task InitializeAsync()
    {
        if (IsInitialized)
            return;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsInitialized)
                return;

            ParityVerified = VerifyMysqlVectors();

            string dbDir = Path.Combine(FileSystem.AppDataDirectory, "doctrine");
            Directory.CreateDirectory(dbDir);
            string dbPath = Path.Combine(dbDir, "catalogs.db");

            // Base SQLite doctrinal sin cifrado por Folio (persiste aunque se purgue la misión)
            var options = new SQLiteConnectionString(
                dbPath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex,
                storeDateTimeAsTicks: true);

            var conn = new SQLiteAsyncConnection(options);
            _ = await conn.ExecuteScalarAsync<string>("PRAGMA journal_mode = WAL;").ConfigureAwait(false);

            await conn.CreateTableAsync<TacticalCatalogItemEntity>().ConfigureAwait(false);
            await conn.CreateTableAsync<CategoryDimTrackEntity>().ConfigureAwait(false);
            await conn.CreateTableAsync<CatTrackUnionIdentityEntity>().ConfigureAwait(false);

            await SeedDefaultDataAsync(conn).ConfigureAwait(false);
            await ReloadCacheAsync(conn).ConfigureAwait(false);

            TryComputeHash(
                TacticalCatalogType.FuentePoiAoi,
                "ITDL",
                out _,
                out _itdlSourceHash,
                out _,
                out _);

            _connection = conn;
            IsInitialized = true;

            _logService.Log(
                "CAT",
                $"catalogs.db listo ({_cacheByCompositeKey.Count} entradas | paridad MySQL: {(ParityVerified ? "OK" : "ERROR")})");
        }
        finally
        {
            _initLock.Release();
        }
    }

    public bool TryComputeHash(
        TacticalCatalogType catalogType,
        string rawDescription,
        out string normalizedDescription,
        out byte[] hashBytes,
        out string hashHex,
        out string errorMessage)
    {
        normalizedDescription = string.Empty;
        hashBytes = [];
        hashHex = string.Empty;
        errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(rawDescription))
        {
            errorMessage = "La descripción no puede estar vacía.";
            return false;
        }

        // Réplica exacta de UPPER(TRIM(NEW.descripcion)) sin eliminar acentos ni espacios internos
        string normalized = rawDescription.Trim().ToUpperInvariant();

        if (!catalogType.UsesUtf8Encoding())
        {
            foreach (char ch in normalized)
            {
                if (ch > 0xFF)
                {
                    errorMessage = $"El carácter '{ch}' no es compatible con LATIN1 en MySQL para este catálogo.";
                    return false;
                }
            }
        }

        byte[] encoded = catalogType.GetHashEncoding().GetBytes(normalized);
        byte[] digest = SHA256.HashData(encoded);

        normalizedDescription = normalized;
        hashBytes = digest;
        hashHex = Convert.ToHexString(digest);
        return true;
    }

    public bool TryResolve(
        TacticalCatalogType catalogType,
        ReadOnlySpan<byte> hashBytes,
        out TacticalCatalogItem? item)
    {
        if (hashBytes.Length != 32)
        {
            item = null;
            return false;
        }

        string hashHex = Convert.ToHexString(hashBytes);
        return TryResolveByHex(catalogType, hashHex, out item);
    }

    public bool TryResolveByHex(
        TacticalCatalogType catalogType,
        string hashHex,
        out TacticalCatalogItem? item)
    {
        if (string.IsNullOrWhiteSpace(hashHex))
        {
            item = null;
            return false;
        }

        string key = BuildCompositeKey(catalogType, hashHex.Trim().ToUpperInvariant());
        return _cacheByCompositeKey.TryGetValue(key, out item);
    }

    public IReadOnlyList<TacticalCatalogItem> GetItems(TacticalCatalogType catalogType)
    {
        return _cacheByCompositeKey.Values
            .Where(i => i.CatalogType == catalogType)
            .OrderBy(i => i.IsCustom)
            .ThenBy(i => i.SourceId)
            .ThenBy(i => i.Descripcion, StringComparer.Ordinal)
            .ToArray();
    }

    public byte[] GetItdlSourceHash()
    {
        if (_itdlSourceHash.Length == 32)
            return _itdlSourceHash;

        TryComputeHash(TacticalCatalogType.FuentePoiAoi, "ITDL", out _, out byte[] digest, out _, out _);
        _itdlSourceHash = digest;
        return digest;
    }

    public bool TryValidateTrackCatalogs(
        ReadOnlySpan<byte> dimBatHash,
        ReadOnlySpan<byte> identityHash,
        ReadOnlySpan<byte> classHash,
        out ResolvedTrackCatalogs? resolved)
    {
        resolved = null;

        if (!TryResolve(TacticalCatalogType.DimencionBatalla, dimBatHash, out var dimBat) || dimBat is null)
            return false;

        if (!TryResolve(TacticalCatalogType.TrackIdentity, identityHash, out var identity) || identity is null)
            return false;

        if (!TryResolve(TacticalCatalogType.ClassTrack, classHash, out var trackClass) || trackClass is null)
            return false;

        resolved = new ResolvedTrackCatalogs(dimBat, identity, trackClass);
        return true;
    }

    public bool TryValidatePoiCatalogs(
        ReadOnlySpan<byte> poiClassHash,
        out TacticalCatalogItem? poiClass)
    {
        return TryResolve(TacticalCatalogType.ClassPoi, poiClassHash, out poiClass) && poiClass is not null;
    }

    public bool TryValidateAoiCatalogs(
        ReadOnlySpan<byte> aoiClassHash,
        ReadOnlySpan<byte> aoiTypeHash,
        out TacticalCatalogItem? aoiClass,
        out TacticalCatalogItem? aoiType)
    {
        aoiClass = null;
        aoiType = null;

        if (!TryResolve(TacticalCatalogType.ClassAoi, aoiClassHash, out var resolvedClass) || resolvedClass is null)
            return false;

        if (!TryResolve(TacticalCatalogType.TypeAoi, aoiTypeHash, out var resolvedType) || resolvedType is null)
            return false;

        aoiClass = resolvedClass;
        aoiType = resolvedType;
        return true;
    }

    public async Task<(bool Success, string Message, TacticalCatalogItem? Item)> AddCustomItemAsync(
        TacticalCatalogType catalogType,
        string rawDescription)
    {
        await InitializeAsync().ConfigureAwait(false);

        if (_connection is null)
            return (false, "Base de catálogos no disponible.", null);

        if (!TryComputeHash(
                catalogType,
                rawDescription,
                out string normalized,
                out byte[] hashBytes,
                out string hashHex,
                out string errorMessage))
        {
            return (false, errorMessage, null);
        }

        string compositeKey = BuildCompositeKey(catalogType, hashHex);
        if (_cacheByCompositeKey.ContainsKey(compositeKey))
        {
            return (false, $"'{normalized}' ya existe en {catalogType.GetDisplayName()}.", null);
        }

        int nextSourceId = GetItems(catalogType).Select(i => i.SourceId).DefaultIfEmpty(0).Max() + 1;

        var entity = new TacticalCatalogItemEntity
        {
            CompositeKey = compositeKey,
            CatalogType = catalogType.ToString(),
            SourceId = nextSourceId,
            Descripcion = normalized,
            HashHex = hashHex,
            HashBytes = hashBytes,
            IsCustom = true
        };

        try
        {
            await _connection.InsertAsync(entity).ConfigureAwait(false);

            var item = new TacticalCatalogItem(
                catalogType,
                nextSourceId,
                normalized,
                hashHex,
                hashBytes,
                IsCustom: true);

            _cacheByCompositeKey[compositeKey] = item;
            _logService.Log("CAT", $"Alta catálogo [{catalogType}] ({hashHex[..8]}...)");

            return (true, $"Agregado '{normalized}' correctamente.", item);
        }
        catch (Exception ex)
        {
            return (false, $"Error guardando en catalogs.db: {ex.Message}", null);
        }
    }

    private async Task SeedDefaultDataAsync(SQLiteAsyncConnection conn)
    {
        List<TacticalCatalogItemEntity> existing = await conn.Table<TacticalCatalogItemEntity>()
            .ToListAsync()
            .ConfigureAwait(false);

        var existingKeys = new HashSet<string>(
            existing.Select(e => e.CompositeKey),
            StringComparer.OrdinalIgnoreCase);

        var toInsert = new List<TacticalCatalogItemEntity>();

        foreach (var entry in TacticalCatalogSeedData.Entries)
        {
            if (!TryComputeHash(
                    entry.CatalogType,
                    entry.Descripcion,
                    out string normalized,
                    out byte[] hashBytes,
                    out string hashHex,
                    out _))
            {
                continue;
            }

            string compositeKey = BuildCompositeKey(entry.CatalogType, hashHex);
            if (existingKeys.Contains(compositeKey))
                continue;

            toInsert.Add(new TacticalCatalogItemEntity
            {
                CompositeKey = compositeKey,
                CatalogType = entry.CatalogType.ToString(),
                SourceId = entry.SourceId,
                Descripcion = normalized,
                HashHex = hashHex,
                HashBytes = hashBytes,
                IsCustom = false
            });
        }

        if (toInsert.Count > 0)
        {
            await conn.InsertAllAsync(toInsert).ConfigureAwait(false);
        }

        int existingCatDim = await conn.Table<CategoryDimTrackEntity>().CountAsync().ConfigureAwait(false);
        if (existingCatDim == 0)
        {
            var dimRows = TacticalCatalogSeedData.CategoryDimLinks
                .Select(x => new CategoryDimTrackEntity
                {
                    IdCatDim = x.Id,
                    IdCategory = x.IdCategory,
                    IdDimBat = x.IdDimBat
                });

            await conn.InsertAllAsync(dimRows).ConfigureAwait(false);
        }

        int existingUnion = await conn.Table<CatTrackUnionIdentityEntity>().CountAsync().ConfigureAwait(false);
        if (existingUnion == 0)
        {
            var unionRows = TacticalCatalogSeedData.TrackUnionIdentityLinks
                .Select(x => new CatTrackUnionIdentityEntity
                {
                    IdCatTkUIdentity = x.Id,
                    IdCategoryTk = x.IdCategoryTk,
                    IdIdentidadTk = x.IdIdentidadTk
                });

            await conn.InsertAllAsync(unionRows).ConfigureAwait(false);
        }
    }

    private async Task ReloadCacheAsync(SQLiteAsyncConnection conn)
    {
        List<TacticalCatalogItemEntity> rows = await conn.Table<TacticalCatalogItemEntity>()
            .ToListAsync()
            .ConfigureAwait(false);

        _cacheByCompositeKey.Clear();

        foreach (var row in rows)
        {
            if (!Enum.TryParse<TacticalCatalogType>(row.CatalogType, ignoreCase: true, out var type))
                continue;

            var item = new TacticalCatalogItem(
                type,
                row.SourceId,
                row.Descripcion,
                row.HashHex,
                row.HashBytes,
                row.IsCustom);

            _cacheByCompositeKey[row.CompositeKey] = item;
        }
    }

    private bool VerifyMysqlVectors()
    {
        bool allOk = true;

        foreach (var vector in TacticalCatalogSeedData.VerificationVectors)
        {
            bool computed = TryComputeHash(
                vector.CatalogType,
                vector.Descripcion,
                out _,
                out _,
                out string actualHex,
                out _);

            if (!computed || !string.Equals(actualHex, vector.ExpectedHashHex, StringComparison.OrdinalIgnoreCase))
            {
                allOk = false;
                System.Diagnostics.Debug.WriteLine(
                    $"[CAT-PARITY-ERR] {vector.CatalogType} '{vector.Descripcion}' | Esperado: {vector.ExpectedHashHex} | Calculado: {actualHex}");
            }
        }

        return allOk;
    }

    private static string BuildCompositeKey(TacticalCatalogType type, string hashHex) =>
        $"{type}|{hashHex}";
}