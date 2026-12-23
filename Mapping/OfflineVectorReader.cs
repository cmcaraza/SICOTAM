using System.Buffers.Binary;
using System.Text.Json;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using SICOTAM.Models;
using SQLite;
using MapBrush = Mapsui.Styles.Brush;
using MapColor = Mapsui.Styles.Color;
using MapFont = Mapsui.Styles.Font;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;
using NtsGeometryCollection = NetTopologySuite.Geometries.GeometryCollection;
using NtsLinearRing = NetTopologySuite.Geometries.LinearRing;
using NtsLineString = NetTopologySuite.Geometries.LineString;
using NtsMultiLineString = NetTopologySuite.Geometries.MultiLineString;
using NtsMultiPoint = NetTopologySuite.Geometries.MultiPoint;
using NtsMultiPolygon = NetTopologySuite.Geometries.MultiPolygon;
using NtsPoint = NetTopologySuite.Geometries.Point;
using NtsPolygon = NetTopologySuite.Geometries.Polygon;

namespace SICOTAM.Mapping;

public static class OfflineVectorReader
{
    private const double VectorLabelMaxResolution = 1500.0;

    private static readonly string[] LabelColumnCandidates =
    [
        "nombre", "name", "nom_vial", "nomvial", "nomgeo", "nom_loc",
        "etiqueta", "label", "titulo", "title", "descripcion", "desc"
    ];

    private static readonly string[] PaletteHex =
    [
        "#38BDF8", // Cian táctico
        "#F59E0B", // Ámbar
        "#A78BFA", // Violeta
        "#34D399", // Esmeralda
        "#FB7185", // Coral
        "#FACC15", // Amarillo
        "#2DD4BF", // Turquesa
        "#F97316"  // Naranja
    ];

    public static IReadOnlyList<OfflineVectorLayerInfo> InspectFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("No se encontró el archivo vectorial.", filePath);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".gpkg" => InspectGeoPackage(filePath),
            ".geojson" or ".json" => [InspectGeoJson(filePath)],
            _ => throw new NotSupportedException("Formato no soportado. Usa archivos .gpkg o .geojson.")
        };
    }

    public static MemoryLayer BuildMapsuiLayer(OfflineVectorLayerInfo layerInfo, bool showLabels)
    {
        string ext = Path.GetExtension(layerInfo.FilePath).ToLowerInvariant();
        List<(NtsGeometry Geometry, string? Label)> items = ext == ".gpkg"
            ? LoadGeoPackageFeatures(layerInfo)
            : LoadGeoJsonFeatures(layerInfo);

        MapColor accent = ParseHexColor(layerInfo.AccentHex, 235);
        MapColor fill = ParseHexColor(layerInfo.AccentHex, 42);
        var darkOutline = new MapColor(11, 18, 32, 230);

        IStyle pointStyle = new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 0.36,
            Fill = new MapBrush(accent),
            Outline = new Pen(darkOutline, 1.5)
        };

        IStyle lineStyle = new VectorStyle
        {
            Line = new Pen(accent, 2.2)
        };

        IStyle polygonStyle = new VectorStyle
        {
            Fill = new MapBrush(fill),
            Outline = new Pen(accent, 2.0)
        };

        var features = new List<IFeature>(items.Count);

        foreach (var (geom, label) in items)
        {
            if (geom.IsEmpty)
                continue;

            var feature = new GeometryFeature(geom);

            if (geom is NtsPoint or NtsMultiPoint)
                feature.Styles.Add(pointStyle);
            else if (geom is NtsLineString or NtsMultiLineString)
                feature.Styles.Add(lineStyle);
            else
                feature.Styles.Add(polygonStyle);

            if (showLabels && !string.IsNullOrWhiteSpace(label))
            {
                feature.Styles.Add(new LabelStyle
                {
                    Text = label,
                    ForeColor = accent,
                    BackColor = new MapBrush(new MapColor(11, 18, 32, 190)),
                    Font = new MapFont { Size = 10, Bold = true },
                    Offset = new Offset(0, -14),
                    HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
                    VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
                    MaxVisible = VectorLabelMaxResolution
                });
            }

            features.Add(feature);
        }

        return new MemoryLayer($"OfflineVector_{layerInfo.LayerKey}")
        {
            Features = features,
            Style = null
        };
    }

    // ==================== GEOPACKAGE (.gpkg) ====================

    private static IReadOnlyList<OfflineVectorLayerInfo> InspectGeoPackage(string filePath)
    {
        var options = new SQLiteConnectionString(
            filePath,
            SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);

        using var conn = new SQLiteConnection(options);

        int hasContents = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('table','view') AND name = 'gpkg_contents'");
        int hasGeomCols = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('table','view') AND name = 'gpkg_geometry_columns'");

        if (hasContents == 0 || hasGeomCols == 0)
            throw new InvalidOperationException("El archivo no es un GeoPackage OGC válido (faltan gpkg_contents / gpkg_geometry_columns).");

        const string sql = """
            SELECT
                c.table_name AS table_name,
                COALESCE(NULLIF(TRIM(c.identifier), ''), c.table_name) AS identifier,
                g.column_name AS column_name,
                COALESCE(NULLIF(TRIM(g.geometry_type_name), ''), 'GEOMETRY') AS geometry_type_name,
                COALESCE(g.srs_id, c.srs_id, 4326) AS srs_id,
                c.min_x AS min_x,
                c.min_y AS min_y,
                c.max_x AS max_x,
                c.max_y AS max_y
            FROM gpkg_contents c
            INNER JOIN gpkg_geometry_columns g ON c.table_name = g.table_name
            WHERE lower(c.data_type) = 'features'
            ORDER BY c.table_name
            """;

        List<GpkgLayerRow> rows = conn.Query<GpkgLayerRow>(sql);
        if (rows.Count == 0)
            throw new InvalidOperationException("Este GeoPackage no contiene capas vectoriales ('features'). Para mapas ráster usa .mbtiles.");

        string fileName = Path.GetFileName(filePath);
        long sizeBytes = new FileInfo(filePath).Length;
        var result = new List<OfflineVectorLayerInfo>(rows.Count);

        foreach (GpkgLayerRow row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.table_name) || string.IsNullOrWhiteSpace(row.column_name))
                continue;

            int count = 0;
            try
            {
                count = conn.ExecuteScalar<int>(
                    $"SELECT COUNT(*) FROM {QuoteIdent(row.table_name)} WHERE {QuoteIdent(row.column_name)} IS NOT NULL");
            }
            catch
            {
                continue;
            }

            if (count <= 0)
                continue;

            (double? minLon, double? minLat, double? maxLon, double? maxLat) =
                NormalizeBoundsToWgs84(row.min_x, row.min_y, row.max_x, row.max_y, row.srs_id);

            string displayName = string.IsNullOrWhiteSpace(row.identifier) ? row.table_name : row.identifier;
            string accentHex = PickAccentHex($"{fileName}::{row.table_name}");

            result.Add(new OfflineVectorLayerInfo(
                fileName,
                filePath,
                row.table_name,
                displayName,
                "GPKG",
                row.geometry_type_name.ToUpperInvariant(),
                row.srs_id,
                count,
                sizeBytes,
                accentHex,
                minLon,
                minLat,
                maxLon,
                maxLat));
        }

        if (result.Count == 0)
            throw new InvalidOperationException("Las capas vectoriales del GeoPackage están vacías.");

        return result;
    }

    private static List<(NtsGeometry Geometry, string? Label)> LoadGeoPackageFeatures(OfflineVectorLayerInfo layerInfo)
    {
        var result = new List<(NtsGeometry, string?)>();

        var options = new SQLiteConnectionString(
            layerInfo.FilePath,
            SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true);

        using var conn = new SQLiteConnection(options);

        List<GpkgGeomColRow> colRows = conn.Query<GpkgGeomColRow>(
            "SELECT column_name, COALESCE(srs_id, 4326) AS srs_id FROM gpkg_geometry_columns WHERE table_name = ? LIMIT 1",
            layerInfo.TableName);

        if (colRows.Count == 0 || string.IsNullOrWhiteSpace(colRows[0].column_name))
            return result;

        string geomCol = colRows[0].column_name;
        int srsId = colRows[0].srs_id;

        string? labelCol = FindLabelColumn(conn, layerInfo.TableName, geomCol);
        string sql = labelCol is not null
            ? $"SELECT {QuoteIdent(geomCol)} AS geom_blob, CAST({QuoteIdent(labelCol)} AS TEXT) AS label_text FROM {QuoteIdent(layerInfo.TableName)} WHERE {QuoteIdent(geomCol)} IS NOT NULL"
            : $"SELECT {QuoteIdent(geomCol)} AS geom_blob, NULL AS label_text FROM {QuoteIdent(layerInfo.TableName)} WHERE {QuoteIdent(geomCol)} IS NOT NULL";

        var wkbReader = new WKBReader { IsStrict = false };
        List<GpkgFeatureRow> rows = conn.Query<GpkgFeatureRow>(sql);

        foreach (GpkgFeatureRow row in rows)
        {
            if (row.geom_blob is not { Length: >= 8 })
                continue;

            NtsGeometry? raw = TryParseGeoPackageGeometry(row.geom_blob, wkbReader, out int blobSrsId);
            if (raw is null || raw.IsEmpty)
                continue;

            int effectiveSrs = blobSrsId > 0 ? blobSrsId : srsId;
            NtsGeometry? mercator = ConvertGeometryToMercator(raw, effectiveSrs);
            if (mercator is not null && !mercator.IsEmpty)
            {
                result.Add((mercator, CleanLabel(row.label_text)));
            }
        }

        return result;
    }

    private static NtsGeometry? TryParseGeoPackageGeometry(byte[] blob, WKBReader wkbReader, out int srsId)
    {
        srsId = 0;

        // Cabecera binaria OGC GeoPackage: 'G' (0x47), 'P' (0x50), version, flags, srs_id (4 bytes), envelope (0..64 bytes) + WKB
        if (blob.Length >= 8 && blob[0] == 0x47 && blob[1] == 0x50)
        {
            byte flags = blob[3];
            bool isLittleEndian = (flags & 0x01) != 0;
            int envelopeIndicator = (flags >> 1) & 0x07;
            bool isEmpty = ((flags >> 4) & 0x01) != 0;

            if (isEmpty)
                return null;

            int envelopeBytes = envelopeIndicator switch
            {
                0 => 0,
                1 => 32, // XY (4 doubles)
                2 => 48, // XYZ (6 doubles)
                3 => 48, // XYM (6 doubles)
                4 => 64, // XYZM (8 doubles)
                _ => -1
            };

            if (envelopeBytes < 0)
                return null;

            srsId = isLittleEndian
                ? BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(4, 4))
                : BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(4, 4));

            int wkbOffset = 8 + envelopeBytes;
            if (wkbOffset >= blob.Length)
                return null;

            byte[] wkb = new byte[blob.Length - wkbOffset];
            Buffer.BlockCopy(blob, wkbOffset, wkb, 0, wkb.Length);

            try
            {
                return wkbReader.Read(wkb);
            }
            catch
            {
                return null;
            }
        }

        // Respaldo si el BLOB fuera WKB OGC puro
        try
        {
            return wkbReader.Read(blob);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindLabelColumn(SQLiteConnection conn, string tableName, string geomColumn)
    {
        try
        {
            List<TableInfoRow> cols = conn.Query<TableInfoRow>($"PRAGMA table_info({QuoteIdent(tableName)})");
            var available = cols
                .Select(c => c.name)
                .Where(n => !string.IsNullOrWhiteSpace(n) &&
                            !string.Equals(n, geomColumn, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            foreach (string candidate in LabelColumnCandidates)
            {
                string? exact = available.FirstOrDefault(c =>
                    string.Equals(c, candidate, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                    return exact;
            }

            foreach (string candidate in LabelColumnCandidates)
            {
                string? partial = available.FirstOrDefault(c =>
                    c.Contains(candidate, StringComparison.OrdinalIgnoreCase));
                if (partial is not null)
                    return partial;
            }
        }
        catch
        {
        }

        return null;
    }

    // ==================== GEOJSON (.geojson) ====================

    private static OfflineVectorLayerInfo InspectGeoJson(string filePath)
    {
        List<(NtsGeometry Geometry, string? Label)> rawItems = ReadGeoJsonRaw(filePath, out string geomType);
        if (rawItems.Count == 0)
            throw new InvalidOperationException("El archivo GeoJSON no contiene geometrías válidas.");

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        foreach (var (geom, _) in rawItems)
        {
            Envelope env = geom.EnvelopeInternal;
            if (env.IsNull) continue;
            if (env.MinX < minX) minX = env.MinX;
            if (env.MinY < minY) minY = env.MinY;
            if (env.MaxX > maxX) maxX = env.MaxX;
            if (env.MaxY > maxY) maxY = env.MaxY;
        }

        bool hasEnv = !double.IsInfinity(minX) && !double.IsInfinity(minY);
        int detectedSrs = hasEnv && (Math.Abs(minX) > 180.0 || Math.Abs(maxX) > 180.0) ? 3857 : 4326;
        (double? minLon, double? minLat, double? maxLon, double? maxLat) = hasEnv
            ? NormalizeBoundsToWgs84(minX, minY, maxX, maxY, detectedSrs)
            : (null, null, null, null);

        string fileName = Path.GetFileName(filePath);
        string displayName = Path.GetFileNameWithoutExtension(fileName);
        long sizeBytes = new FileInfo(filePath).Length;

        return new OfflineVectorLayerInfo(
            fileName,
            filePath,
            "geojson",
            displayName,
            "GEOJSON",
            geomType,
            detectedSrs,
            rawItems.Count,
            sizeBytes,
            PickAccentHex($"{fileName}::geojson"),
            minLon,
            minLat,
            maxLon,
            maxLat);
    }

    private static List<(NtsGeometry Geometry, string? Label)> LoadGeoJsonFeatures(OfflineVectorLayerInfo layerInfo)
    {
        List<(NtsGeometry Geometry, string? Label)> rawItems = ReadGeoJsonRaw(layerInfo.FilePath, out _);
        var converted = new List<(NtsGeometry, string?)>(rawItems.Count);

        foreach (var (raw, label) in rawItems)
        {
            NtsGeometry? mercator = ConvertGeometryToMercator(raw, layerInfo.SrsId);
            if (mercator is not null && !mercator.IsEmpty)
            {
                converted.Add((mercator, label));
            }
        }

        return converted;
    }

    private static List<(NtsGeometry Geometry, string? Label)> ReadGeoJsonRaw(string filePath, out string dominantType)
    {
        var items = new List<(NtsGeometry, string?)>();
        var typesSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using FileStream fs = File.OpenRead(filePath);
        using JsonDocument doc = JsonDocument.Parse(fs);
        JsonElement root = doc.RootElement;

        string rootType = root.TryGetProperty("type", out JsonElement tProp) ? (tProp.GetString() ?? string.Empty) : string.Empty;

        if (string.Equals(rootType, "FeatureCollection", StringComparison.OrdinalIgnoreCase) &&
            root.TryGetProperty("features", out JsonElement featuresEl) &&
            featuresEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement featEl in featuresEl.EnumerateArray())
            {
                ExtractGeoJsonFeature(featEl, items, typesSeen);
            }
        }
        else if (string.Equals(rootType, "Feature", StringComparison.OrdinalIgnoreCase))
        {
            ExtractGeoJsonFeature(root, items, typesSeen);
        }
        else if (!string.IsNullOrWhiteSpace(rootType))
        {
            NtsGeometry? geom = ParseGeoJsonGeometry(root);
            if (geom is not null && !geom.IsEmpty)
            {
                items.Add((geom, null));
                typesSeen.Add(geom.GeometryType.ToUpperInvariant());
            }
        }

        dominantType = typesSeen.Count == 1 ? typesSeen.First() : (typesSeen.Count > 1 ? "MIXTO" : "GEOMETRY");
        return items;
    }

    private static void ExtractGeoJsonFeature(
        JsonElement featureEl,
        List<(NtsGeometry Geometry, string? Label)> sink,
        HashSet<string> typesSeen)
    {
        if (!featureEl.TryGetProperty("geometry", out JsonElement geomEl) ||
            geomEl.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        NtsGeometry? geom = ParseGeoJsonGeometry(geomEl);
        if (geom is null || geom.IsEmpty)
            return;

        string? label = null;
        if (featureEl.TryGetProperty("properties", out JsonElement propsEl) &&
            propsEl.ValueKind == JsonValueKind.Object)
        {
            label = ExtractGeoJsonLabel(propsEl);
        }

        sink.Add((geom, label));
        typesSeen.Add(geom.GeometryType.ToUpperInvariant());
    }

    private static string? ExtractGeoJsonLabel(JsonElement propsEl)
    {
        var props = new List<(string Name, string Value)>();
        foreach (JsonProperty prop in propsEl.EnumerateObject())
        {
            string? val = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number => prop.Value.GetRawText(),
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(val))
                props.Add((prop.Name, val));
        }

        foreach (string candidate in LabelColumnCandidates)
        {
            var exact = props.FirstOrDefault(p =>
                string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(exact.Value))
                return CleanLabel(exact.Value);
        }

        foreach (string candidate in LabelColumnCandidates)
        {
            var partial = props.FirstOrDefault(p =>
                p.Name.Contains(candidate, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(partial.Value))
                return CleanLabel(partial.Value);
        }

        return null;
    }

    private static NtsGeometry? ParseGeoJsonGeometry(JsonElement geomEl)
    {
        if (!geomEl.TryGetProperty("type", out JsonElement typeEl))
            return null;

        string type = typeEl.GetString() ?? string.Empty;
        var factory = GeometryFactory.Default;

        if (string.Equals(type, "GeometryCollection", StringComparison.OrdinalIgnoreCase))
        {
            if (!geomEl.TryGetProperty("geometries", out JsonElement geomsEl) ||
                geomsEl.ValueKind != JsonValueKind.Array)
                return null;

            var list = new List<NtsGeometry>();
            foreach (JsonElement child in geomsEl.EnumerateArray())
            {
                NtsGeometry? g = ParseGeoJsonGeometry(child);
                if (g is not null && !g.IsEmpty)
                    list.Add(g);
            }

            return list.Count > 0 ? factory.CreateGeometryCollection(list.ToArray()) : null;
        }

        if (!geomEl.TryGetProperty("coordinates", out JsonElement coordsEl) ||
            coordsEl.ValueKind != JsonValueKind.Array)
            return null;

        return type.ToUpperInvariant() switch
        {
            "POINT" => TryReadCoord(coordsEl, out NtsCoordinate c) ? factory.CreatePoint(c) : null,
            "MULTIPOINT" => BuildMultiPoint(coordsEl, factory),
            "LINESTRING" => BuildLineString(coordsEl, factory),
            "MULTILINESTRING" => BuildMultiLineString(coordsEl, factory),
            "POLYGON" => BuildPolygon(coordsEl, factory),
            "MULTIPOLYGON" => BuildMultiPolygon(coordsEl, factory),
            _ => null
        };
    }

    private static NtsMultiPoint? BuildMultiPoint(JsonElement arr, GeometryFactory factory)
    {
        var pts = new List<NtsPoint>();
        foreach (JsonElement el in arr.EnumerateArray())
        {
            if (TryReadCoord(el, out NtsCoordinate c))
                pts.Add(factory.CreatePoint(c));
        }

        return pts.Count > 0 ? factory.CreateMultiPoint(pts.ToArray()) : null;
    }

    private static NtsLineString? BuildLineString(JsonElement arr, GeometryFactory factory)
    {
        NtsCoordinate[] coords = ReadCoordList(arr);
        return coords.Length >= 2 ? factory.CreateLineString(coords) : null;
    }

    private static NtsMultiLineString? BuildMultiLineString(JsonElement arr, GeometryFactory factory)
    {
        var lines = new List<NtsLineString>();
        foreach (JsonElement lineEl in arr.EnumerateArray())
        {
            NtsLineString? line = BuildLineString(lineEl, factory);
            if (line is not null)
                lines.Add(line);
        }

        return lines.Count > 0 ? factory.CreateMultiLineString(lines.ToArray()) : null;
    }

    private static NtsPolygon? BuildPolygon(JsonElement ringsArr, GeometryFactory factory)
    {
        var rings = new List<NtsLinearRing>();
        foreach (JsonElement ringEl in ringsArr.EnumerateArray())
        {
            NtsLinearRing? ring = BuildLinearRing(ReadCoordList(ringEl), factory);
            if (ring is not null)
                rings.Add(ring);
        }

        if (rings.Count == 0)
            return null;

        NtsLinearRing shell = rings[0];
        NtsLinearRing[] holes = rings.Count > 1 ? rings.Skip(1).ToArray() : [];
        return factory.CreatePolygon(shell, holes);
    }

    private static NtsMultiPolygon? BuildMultiPolygon(JsonElement polysArr, GeometryFactory factory)
    {
        var polys = new List<NtsPolygon>();
        foreach (JsonElement polyEl in polysArr.EnumerateArray())
        {
            NtsPolygon? p = BuildPolygon(polyEl, factory);
            if (p is not null)
                polys.Add(p);
        }

        return polys.Count > 0 ? factory.CreateMultiPolygon(polys.ToArray()) : null;
    }

    private static NtsCoordinate[] ReadCoordList(JsonElement arr)
    {
        if (arr.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<NtsCoordinate>();
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (TryReadCoord(item, out NtsCoordinate c))
                list.Add(c);
        }

        return list.ToArray();
    }

    private static bool TryReadCoord(JsonElement el, out NtsCoordinate coord)
    {
        coord = default!;
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < 2)
            return false;

        if (!el[0].TryGetDouble(out double x) || !el[1].TryGetDouble(out double y))
            return false;

        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
            return false;

        coord = new NtsCoordinate(x, y);
        return true;
    }

    // ==================== PROYECCIÓN A WEB MERCATOR ====================

    private static NtsGeometry? ConvertGeometryToMercator(NtsGeometry geom, int srsId)
    {
        bool alreadyMercator = srsId == 3857;
        if (alreadyMercator)
            return geom;

        // Si las coordenadas exceden WGS-84, asumir que ya están en metros proyectados
        Envelope env = geom.EnvelopeInternal;
        if (!env.IsNull && (Math.Abs(env.MinX) > 180.0 || Math.Abs(env.MaxX) > 180.0))
            return geom;

        return TransformLonLatGeometryToMercator(geom, GeometryFactory.Default);
    }

    private static NtsGeometry? TransformLonLatGeometryToMercator(NtsGeometry geom, GeometryFactory factory)
    {
        switch (geom)
        {
            case NtsPoint pt:
                return factory.CreatePoint(LonLatToMercator(pt.Coordinate));

            case NtsLineString line:
                {
                    NtsCoordinate[] coords = line.Coordinates.Select(LonLatToMercator).ToArray();
                    return coords.Length >= 2 ? factory.CreateLineString(coords) : null;
                }

            case NtsPolygon poly:
                {
                    NtsLinearRing? shell = BuildLinearRing(
                        poly.ExteriorRing.Coordinates.Select(LonLatToMercator).ToArray(),
                        factory);
                    if (shell is null)
                        return null;

                    var holes = new List<NtsLinearRing>();
                    for (int i = 0; i < poly.NumInteriorRings; i++)
                    {
                        NtsLinearRing? hole = BuildLinearRing(
                            poly.GetInteriorRingN(i).Coordinates.Select(LonLatToMercator).ToArray(),
                            factory);
                        if (hole is not null)
                            holes.Add(hole);
                    }

                    return factory.CreatePolygon(shell, holes.ToArray());
                }

            case NtsMultiPoint mp:
                {
                    var pts = new List<NtsPoint>();
                    for (int i = 0; i < mp.NumGeometries; i++)
                    {
                        if (TransformLonLatGeometryToMercator(mp.GetGeometryN(i), factory) is NtsPoint p)
                            pts.Add(p);
                    }

                    return pts.Count > 0 ? factory.CreateMultiPoint(pts.ToArray()) : null;
                }

            case NtsMultiLineString ml:
                {
                    var lines = new List<NtsLineString>();
                    for (int i = 0; i < ml.NumGeometries; i++)
                    {
                        if (TransformLonLatGeometryToMercator(ml.GetGeometryN(i), factory) is NtsLineString l)
                            lines.Add(l);
                    }

                    return lines.Count > 0 ? factory.CreateMultiLineString(lines.ToArray()) : null;
                }

            case NtsMultiPolygon mpoly:
                {
                    var polys = new List<NtsPolygon>();
                    for (int i = 0; i < mpoly.NumGeometries; i++)
                    {
                        if (TransformLonLatGeometryToMercator(mpoly.GetGeometryN(i), factory) is NtsPolygon p)
                            polys.Add(p);
                    }

                    return polys.Count > 0 ? factory.CreateMultiPolygon(polys.ToArray()) : null;
                }

            case NtsGeometryCollection col:
                {
                    var children = new List<NtsGeometry>();
                    for (int i = 0; i < col.NumGeometries; i++)
                    {
                        NtsGeometry? child = TransformLonLatGeometryToMercator(col.GetGeometryN(i), factory);
                        if (child is not null && !child.IsEmpty)
                            children.Add(child);
                    }

                    return children.Count > 0 ? factory.CreateGeometryCollection(children.ToArray()) : null;
                }

            default:
                return null;
        }
    }

    private static NtsCoordinate LonLatToMercator(NtsCoordinate c)
    {
        double clampedLon = Math.Clamp(c.X, -180.0, 180.0);
        double clampedLat = Math.Clamp(c.Y, -85.0511, 85.0511);
        var (mx, my) = SphericalMercator.FromLonLat(clampedLon, clampedLat);
        return new NtsCoordinate(mx, my);
    }

    private static NtsLinearRing? BuildLinearRing(NtsCoordinate[] coords, GeometryFactory factory)
    {
        if (coords.Length < 3)
            return null;

        var list = new List<NtsCoordinate>(coords.Length + 1);
        list.AddRange(coords);

        if (!list[0].Equals2D(list[^1]))
            list.Add(new NtsCoordinate(list[0].X, list[0].Y));

        if (list.Count < 4)
            return null;

        return factory.CreateLinearRing(list.ToArray());
    }

    private static (double? MinLon, double? MinLat, double? MaxLon, double? MaxLat) NormalizeBoundsToWgs84(
        double? minX, double? minY, double? maxX, double? maxY, int srsId)
    {
        if (!minX.HasValue || !minY.HasValue || !maxX.HasValue || !maxY.HasValue)
            return (null, null, null, null);

        if (Math.Abs(minX.Value) < 1e-9 && Math.Abs(minY.Value) < 1e-9 &&
            Math.Abs(maxX.Value) < 1e-9 && Math.Abs(maxY.Value) < 1e-9)
        {
            return (null, null, null, null);
        }

        if (srsId == 3857 || Math.Abs(minX.Value) > 180.0 || Math.Abs(maxX.Value) > 180.0)
        {
            var (lon1, lat1) = SphericalMercator.ToLonLat(minX.Value, minY.Value);
            var (lon2, lat2) = SphericalMercator.ToLonLat(maxX.Value, maxY.Value);
            return (Math.Min(lon1, lon2), Math.Min(lat1, lat2), Math.Max(lon1, lon2), Math.Max(lat1, lat2));
        }

        return (minX, minY, maxX, maxY);
    }

    private static string? CleanLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim();
        return trimmed.Length > 36 ? trimmed[..36] : trimmed;
    }

    private static string PickAccentHex(string key)
    {
        int hash = 17;
        foreach (char ch in key)
            hash = unchecked((hash * 31) + ch);

        int idx = Math.Abs(hash) % PaletteHex.Length;
        return PaletteHex[idx];
    }

    private static MapColor ParseHexColor(string hex, int alpha)
    {
        string clean = hex.TrimStart('#');
        if (clean.Length == 6 &&
            int.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out int r) &&
            int.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out int g) &&
            int.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out int b))
        {
            return new MapColor(r, g, b, alpha);
        }

        return new MapColor(56, 189, 248, alpha);
    }

    private static string QuoteIdent(string name) =>
        "\"" + name.Replace("\"", "\"\"") + "\"";

    private sealed class GpkgLayerRow
    {
        public string table_name { get; set; } = string.Empty;
        public string identifier { get; set; } = string.Empty;
        public string column_name { get; set; } = string.Empty;
        public string geometry_type_name { get; set; } = string.Empty;
        public int srs_id { get; set; }
        public double? min_x { get; set; }
        public double? min_y { get; set; }
        public double? max_x { get; set; }
        public double? max_y { get; set; }
    }

    private sealed class GpkgGeomColRow
    {
        public string column_name { get; set; } = string.Empty;
        public int srs_id { get; set; }
    }

    private sealed class GpkgFeatureRow
    {
        public byte[]? geom_blob { get; set; }
        public string? label_text { get; set; }
    }

    private sealed class TableInfoRow
    {
        public string name { get; set; } = string.Empty;
    }
}