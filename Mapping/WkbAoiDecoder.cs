using Mapsui.Projections;
using NetTopologySuite.IO;
using SICOTAM.Models;
using SICOTAM.Protocol;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;
using NtsGeometryCollection = NetTopologySuite.Geometries.GeometryCollection;
using NtsLineString = NetTopologySuite.Geometries.LineString;
using NtsLinearRing = NetTopologySuite.Geometries.LinearRing;
using NtsPoint = NetTopologySuite.Geometries.Point;
using NtsPolygon = NetTopologySuite.Geometries.Polygon;

namespace SICOTAM.Mapping;

public sealed record DecodedAoiGeometry(
    NtsGeometry MercatorGeometry,
    double CenterLatitude,
    double CenterLongitude);

public static class WkbAoiDecoder
{
    // En ITZAMNÁ / SICOTAM el radio viaja en kilómetros flotantes (1.0 = 1 km, 0.500 = 500 m, 0.01 = 10 m)
    // Factor centralizado en ItdlConstants para validación cruzada en compuerta RF contra ITZAMNÁ.
    private const double RadiusToMetersMultiplier = ItdlConstants.AoiRadiusToMetersMultiplier;
    private const int CircleSegments = ItdlConstants.AoiCircleSegments;

    public static bool TryExtractEditableVertices(
        byte[]? wkbBytes,
        AoiShapeKind shape,
        out List<(double Lat, double Lon)> vertices)
    {
        vertices = [];

        if (wkbBytes is not { Length: >= 5 })
            return false;

        NtsGeometry? rawWgs84 = TryReadWkb(wkbBytes);
        if (rawWgs84 is null || rawWgs84.IsEmpty)
            return false;

        List<(double Lon, double Lat)> rawPoints = ExtractLonLatPoints(rawWgs84);
        if (rawPoints.Count == 0)
            return false;

        var cleaned = new List<(double Lat, double Lon)>(rawPoints.Count);
        foreach (var pt in rawPoints)
        {
            if (cleaned.Count == 0 ||
                Math.Abs(cleaned[^1].Lat - pt.Lat) > 1e-7 ||
                Math.Abs(cleaned[^1].Lon - pt.Lon) > 1e-7)
            {
                cleaned.Add((pt.Lat, pt.Lon));
            }
        }

        switch (shape)
        {
            case AoiShapeKind.Circle:
                if (cleaned.Count < 1)
                    return false;
                vertices = [cleaned[0]];
                return true;

            case AoiShapeKind.Polyline:
                if (cleaned.Count < 2)
                    return false;
                vertices = cleaned;
                return true;

            case AoiShapeKind.Polygon:
                // Eliminar vértice de cierre duplicado (anillos OGC estándar) antes de precargar en el editor
                if (cleaned.Count > 1 &&
                    Math.Abs(cleaned[0].Lat - cleaned[^1].Lat) <= 1e-7 &&
                    Math.Abs(cleaned[0].Lon - cleaned[^1].Lon) <= 1e-7)
                {
                    cleaned.RemoveAt(cleaned.Count - 1);
                }

                if (cleaned.Count < 3)
                    return false;

                vertices = cleaned;
                return true;

            default:
                return false;
        }
    }

    public static DecodedAoiGeometry? Decode(byte[]? wkbBytes, string areaTypeName, float radiusKm)
    {
        if (wkbBytes is not { Length: >= 5 })
            return null;

        NtsGeometry? rawWgs84 = TryReadWkb(wkbBytes);
        if (rawWgs84 is null || rawWgs84.IsEmpty)
            return null;

        List<(double Lon, double Lat)> points = ExtractLonLatPoints(rawWgs84);
        if (points.Count == 0)
            return null;

        string normalizedType = (areaTypeName ?? string.Empty).Trim().ToUpperInvariant();

        // 1. CÍRCULO (centro + radio en km)
        if (normalizedType.Contains("CIRCULO") || normalizedType.Contains("CÍRCULO"))
        {
            var center = points[0];
            double radiusMeters = radiusKm > 0
                ? radiusKm * RadiusToMetersMultiplier
                : ItdlConstants.AoiDefaultCircleRadiusMeters;

            NtsPolygon circlePoly = BuildCircleMercatorPolygon(center.Lon, center.Lat, radiusMeters);
            return new DecodedAoiGeometry(circlePoly, center.Lat, center.Lon);
        }

        // 2. POLILÍNEA
        if (normalizedType.Contains("POLILINEA") || normalizedType.Contains("POLILÍNEA"))
        {
            if (points.Count == 1)
            {
                var p = points[0];
                var (mx, my) = SphericalMercator.FromLonLat(p.Lon, p.Lat);
                return new DecodedAoiGeometry(new NtsPoint(mx, my), p.Lat, p.Lon);
            }

            NtsCoordinate[] lineCoords = points.Select(ToMercatorCoord).ToArray();
            var (cLat, cLon) = ComputeAverageCenter(points);
            return new DecodedAoiGeometry(new NtsLineString(lineCoords), cLat, cLon);
        }

        // 3. RECTÁNGULO (solo para recepción desde ITZAMNÁ si existiera uno histórico)
        if (normalizedType.Contains("RECTANGULO") || normalizedType.Contains("RECTÁNGULO"))
        {
            if (points.Count == 2)
            {
                double minLon = Math.Min(points[0].Lon, points[1].Lon);
                double maxLon = Math.Max(points[0].Lon, points[1].Lon);
                double minLat = Math.Min(points[0].Lat, points[1].Lat);
                double maxLat = Math.Max(points[0].Lat, points[1].Lat);

                var rectPoints = new List<(double Lon, double Lat)>
                {
                    (minLon, minLat),
                    (maxLon, minLat),
                    (maxLon, maxLat),
                    (minLon, maxLat),
                    (minLon, minLat)
                };

                NtsPolygon rectPoly = BuildMercatorPolygon(rectPoints);
                return new DecodedAoiGeometry(rectPoly, (minLat + maxLat) / 2.0, (minLon + maxLon) / 2.0);
            }

            if (points.Count >= 3)
            {
                NtsPolygon poly = BuildMercatorPolygon(points);
                var (cLat, cLon) = ComputeAverageCenter(points);
                return new DecodedAoiGeometry(poly, cLat, cLon);
            }
        }

        // 4. POLÍGONO o geometría general
        if (points.Count >= 3)
        {
            NtsPolygon poly = BuildMercatorPolygon(points);
            var (cLat, cLon) = ComputeAverageCenter(points);
            return new DecodedAoiGeometry(poly, cLat, cLon);
        }

        if (points.Count == 2)
        {
            NtsCoordinate[] coords = points.Select(ToMercatorCoord).ToArray();
            var (cLat, cLon) = ComputeAverageCenter(points);
            return new DecodedAoiGeometry(new NtsLineString(coords), cLat, cLon);
        }

        var single = points[0];
        var (sx, sy) = SphericalMercator.FromLonLat(single.Lon, single.Lat);
        return new DecodedAoiGeometry(new NtsPoint(sx, sy), single.Lat, single.Lon);
    }

    private static NtsGeometry? TryReadWkb(byte[] bytes)
    {
        var reader = new WKBReader { IsStrict = false };

        // Intento 1: WKB OGC puro (lo que emite WkbAoiEncoder y ST_AsWKB en MySQL)
        if (bytes[0] is 0x00 or 0x01)
        {
            try
            {
                return reader.Read(bytes);
            }
            catch
            {
            }
        }

        // Intento 2: Formato interno MySQL GEOMETRY (4 bytes SRID + WKB estándar)
        if (bytes.Length >= 9 && bytes[4] is 0x00 or 0x01)
        {
            try
            {
                byte[] trimmed = new byte[bytes.Length - 4];
                Buffer.BlockCopy(bytes, 4, trimmed, 0, trimmed.Length);
                return reader.Read(trimmed);
            }
            catch
            {
            }
        }

        return null;
    }

    private static List<(double Lon, double Lat)> ExtractLonLatPoints(NtsGeometry geometry)
    {
        var result = new List<(double Lon, double Lat)>();

        // Formato oficial ITZAMNÁ: GeometryCollection(Point(lat lon), ...)
        if (geometry is NtsGeometryCollection collection)
        {
            for (int i = 0; i < collection.NumGeometries; i++)
            {
                NtsGeometry sub = collection.GetGeometryN(i);
                foreach (NtsCoordinate c in sub.Coordinates)
                {
                    double lat = c.X;
                    double lon = c.Y;
                    if (IsValidLonLat(lon, lat))
                    {
                        result.Add((lon, lat));
                    }
                }
            }

            return result;
        }

        // Respaldo para geometrías OGC estándar (Lon, Lat) con autodetección si viniera (Lat, Lon)
        NtsCoordinate[] rawCoords = geometry is NtsPolygon polygon
            ? polygon.ExteriorRing.Coordinates
            : geometry.Coordinates;

        foreach (NtsCoordinate c in rawCoords)
        {
            if (IsValidLonLat(lon: c.X, lat: c.Y))
            {
                result.Add((c.X, c.Y));
            }
            else if (IsValidLonLat(lon: c.Y, lat: c.X))
            {
                result.Add((c.Y, c.X));
            }
        }

        return result;
    }

    private static NtsPolygon BuildMercatorPolygon(List<(double Lon, double Lat)> lonLatPoints)
    {
        var ringCoords = lonLatPoints.Select(ToMercatorCoord).ToList();

        if (!ringCoords[0].Equals2D(ringCoords[^1]))
        {
            ringCoords.Add(new NtsCoordinate(ringCoords[0].X, ringCoords[0].Y));
        }

        while (ringCoords.Count < 4)
        {
            ringCoords.Add(new NtsCoordinate(ringCoords[0].X, ringCoords[0].Y));
        }

        return new NtsPolygon(new NtsLinearRing(ringCoords.ToArray()));
    }

    private static NtsPolygon BuildCircleMercatorPolygon(double centerLon, double centerLat, double radiusMeters)
    {
        const double EarthRadiusMeters = 6_371_000.0;
        double latRad = centerLat * Math.PI / 180.0;
        double lonRad = centerLon * Math.PI / 180.0;
        double angularDist = radiusMeters / EarthRadiusMeters;

        var coords = new NtsCoordinate[CircleSegments + 1];

        for (int i = 0; i < CircleSegments; i++)
        {
            double bearing = 2.0 * Math.PI * i / CircleSegments;

            double destLatRad = Math.Asin(
                (Math.Sin(latRad) * Math.Cos(angularDist)) +
                (Math.Cos(latRad) * Math.Sin(angularDist) * Math.Cos(bearing)));

            double destLonRad = lonRad + Math.Atan2(
                Math.Sin(bearing) * Math.Sin(angularDist) * Math.Cos(latRad),
                Math.Cos(angularDist) - (Math.Sin(latRad) * Math.Sin(destLatRad)));

            double destLon = destLonRad * 180.0 / Math.PI;
            double destLat = destLatRad * 180.0 / Math.PI;

            var (mx, my) = SphericalMercator.FromLonLat(destLon, destLat);
            coords[i] = new NtsCoordinate(mx, my);
        }

        coords[CircleSegments] = new NtsCoordinate(coords[0].X, coords[0].Y);
        return new NtsPolygon(new NtsLinearRing(coords));
    }

    private static NtsCoordinate ToMercatorCoord((double Lon, double Lat) p)
    {
        var (x, y) = SphericalMercator.FromLonLat(p.Lon, p.Lat);
        return new NtsCoordinate(x, y);
    }

    private static (double CenterLat, double CenterLon) ComputeAverageCenter(List<(double Lon, double Lat)> points)
    {
        int count = points.Count;
        if (count > 1 && points[0].Equals(points[^1]))
        {
            count--;
        }

        double sumLat = 0;
        double sumLon = 0;
        for (int i = 0; i < count; i++)
        {
            sumLon += points[i].Lon;
            sumLat += points[i].Lat;
        }

        return (sumLat / count, sumLon / count);
    }

    private static bool IsValidLonLat(double lon, double lat) =>
        !double.IsNaN(lon) && !double.IsNaN(lat) &&
        !double.IsInfinity(lon) && !double.IsInfinity(lat) &&
        lat is >= -85.0511 and <= 85.0511 &&
        lon is >= -180.0 and <= 180.0;
}