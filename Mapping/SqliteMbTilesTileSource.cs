using System.Globalization;
using BruTile;
using BruTile.Predefined;
using SICOTAM.Models;
using SQLite;

namespace SICOTAM.Mapping;

public sealed class SqliteMbTilesTileSource : ILocalTileSource, IDisposable
{
    private readonly object _sync = new();
    private SQLiteConnection? _connection;
    private bool _disposed;

    public ITileSchema Schema { get; }
    public string Name { get; }
    public Attribution Attribution { get; }
    public OfflineMapInfo MapInfo { get; }

    public SqliteMbTilesTileSource(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("No se encontró el archivo MBTiles.", filePath);

        var options = new SQLiteConnectionString(
            filePath,
            SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);

        _connection = new SQLiteConnection(options);
        MapInfo = ReadMetadataInternal(_connection, filePath);

        Name = MapInfo.DisplayName;
        Attribution = new Attribution($"Offline: {MapInfo.DisplayName}");

        // Esquema Web Mercator con eje Y en modo TMS (estándar MBTiles / QGIS)
        Schema = new GlobalSphericalMercator(
            format: MapInfo.Format,
            yAxis: YAxis.TMS,
            minZoomLevel: MapInfo.MinZoom,
            maxZoomLevel: MapInfo.MaxZoom,
            name: MapInfo.DisplayName);
    }

    public Task<byte[]?> GetTileAsync(TileInfo tileInfo)
    {
        if (_disposed)
            return Task.FromResult<byte[]?>(null);

        byte[]? data = ReadTileBytes(tileInfo.Index.Level, tileInfo.Index.Col, tileInfo.Index.Row);
        return Task.FromResult(data);
    }

    private byte[]? ReadTileBytes(int zoomLevel, int col, int row)
    {
        lock (_sync)
        {
            if (_disposed || _connection is null)
                return null;

            try
            {
                List<TileBlobRow> rows = _connection.Query<TileBlobRow>(
                    "SELECT tile_data FROM tiles WHERE zoom_level = ? AND tile_column = ? AND tile_row = ? LIMIT 1",
                    zoomLevel,
                    col,
                    row);

                return rows.Count > 0 ? rows[0].tile_data : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static OfflineMapInfo InspectFile(string filePath)
    {
        var options = new SQLiteConnectionString(
            filePath,
            SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);

        using var conn = new SQLiteConnection(options);
        return ReadMetadataInternal(conn, filePath);
    }

    private static OfflineMapInfo ReadMetadataInternal(SQLiteConnection conn, string filePath)
    {
        int hasTilesTable = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('table','view') AND name = 'tiles'");
        if (hasTilesTable == 0)
            throw new InvalidOperationException("El archivo no contiene la tabla 'tiles' de MBTiles.");

        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int hasMetadataTable = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('table','view') AND name = 'metadata'");

        if (hasMetadataTable > 0)
        {
            foreach (MetadataRow row in conn.Query<MetadataRow>("SELECT name, value FROM metadata"))
            {
                if (!string.IsNullOrWhiteSpace(row.name))
                    meta[row.name.Trim()] = row.value?.Trim() ?? string.Empty;
            }
        }

        string format = meta.TryGetValue("format", out string? fmt) && !string.IsNullOrWhiteSpace(fmt)
            ? fmt.ToLowerInvariant()
            : "jpg";

        if (format == "pbf" || format == "mvt")
            throw new NotSupportedException("Este MBTiles contiene teselas vectoriales (PBF/MVT). Exporta en formato JPG o PNG.");

        List<ZoomRangeRow> rangeRows = conn.Query<ZoomRangeRow>(
            "SELECT COALESCE(MIN(zoom_level), 0) AS min_z, COALESCE(MAX(zoom_level), 15) AS max_z, COUNT(*) AS total FROM tiles");

        if (rangeRows.Count == 0 || rangeRows[0].total == 0)
            throw new InvalidOperationException("El archivo MBTiles no contiene teselas.");

        int minZoom = rangeRows[0].min_z;
        int maxZoom = rangeRows[0].max_z;

        double? minLon = null, minLat = null, maxLon = null, maxLat = null;
        if (meta.TryGetValue("bounds", out string? boundsStr) && !string.IsNullOrWhiteSpace(boundsStr))
        {
            string[] parts = boundsStr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double b0) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b1) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double b2) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double b3))
            {
                minLon = b0;
                minLat = b1;
                maxLon = b2;
                maxLat = b3;
            }
        }

        string fileName = Path.GetFileName(filePath);
        string displayName = meta.TryGetValue("name", out string? name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : Path.GetFileNameWithoutExtension(fileName);

        long sizeBytes = new FileInfo(filePath).Length;

        return new OfflineMapInfo(
            fileName,
            filePath,
            displayName,
            format,
            minZoom,
            maxZoom,
            sizeBytes,
            minLon,
            minLat,
            maxLon,
            maxLat);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _connection?.Dispose();
            _connection = null;
        }
    }

    private sealed class MetadataRow
    {
        public string name { get; set; } = string.Empty;
        public string value { get; set; } = string.Empty;
    }

    private sealed class TileBlobRow
    {
        public byte[]? tile_data { get; set; }
    }

    private sealed class ZoomRangeRow
    {
        public int min_z { get; set; }
        public int max_z { get; set; }
        public long total { get; set; }
    }
}