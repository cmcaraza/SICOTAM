using NetTopologySuite.IO;
using SICOTAM.Models;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;
using NtsGeometryCollection = NetTopologySuite.Geometries.GeometryCollection;
using NtsPoint = NetTopologySuite.Geometries.Point;

namespace SICOTAM.Mapping;

public static class WkbAoiEncoder
{
    public static byte[]? Encode(
        AoiShapeKind shape,
        IReadOnlyList<(double Lat, double Lon)> vertices,
        out int effectivePointsCount,
        out string errorMessage)
    {
        effectivePointsCount = 0;
        errorMessage = string.Empty;

        if (vertices is null || vertices.Count == 0)
        {
            errorMessage = "Debes agregar al menos una coordenada válida.";
            return null;
        }

        // Filtrar puntos consecutivos duplicados
        var cleaned = new List<(double Lat, double Lon)>(vertices.Count);
        foreach (var v in vertices)
        {
            if (!IsValidLatLon(v.Lat, v.Lon))
            {
                errorMessage = "Existen coordenadas fuera de rango WGS-84.";
                return null;
            }

            if (cleaned.Count == 0 ||
                Math.Abs(cleaned[^1].Lat - v.Lat) > 1e-7 ||
                Math.Abs(cleaned[^1].Lon - v.Lon) > 1e-7)
            {
                cleaned.Add(v);
            }
        }

        List<(double Lat, double Lon)> pointsToEncode;

        switch (shape)
        {
            case AoiShapeKind.Circle:
                pointsToEncode = [cleaned[0]];
                effectivePointsCount = 1;
                break;

            case AoiShapeKind.Polyline:
                if (cleaned.Count < 2)
                {
                    errorMessage = "Una POLILÍNEA requiere al menos 2 vértices distintos.";
                    return null;
                }

                pointsToEncode = cleaned;
                effectivePointsCount = cleaned.Count;
                break;

            case AoiShapeKind.Polygon:
                // Si el operador cerró manualmente el último punto igual al primero, no duplicarlo
                if (cleaned.Count > 1 &&
                    Math.Abs(cleaned[0].Lat - cleaned[^1].Lat) <= 1e-7 &&
                    Math.Abs(cleaned[0].Lon - cleaned[^1].Lon) <= 1e-7)
                {
                    cleaned.RemoveAt(cleaned.Count - 1);
                }

                if (cleaned.Count < 3)
                {
                    errorMessage = "Un POLÍGONO requiere al menos 3 vértices distintos.";
                    return null;
                }

                pointsToEncode = cleaned;
                effectivePointsCount = cleaned.Count;
                break;

            default:
                errorMessage = "Tipo de geometría AOI no soportado.";
                return null;
        }

        // Convención nativa ITZAMNÁ / MySQL: GEOMETRYCOLLECTION(POINT(lat lon), ...)
        var ntsPoints = new NtsGeometry[pointsToEncode.Count];
        for (int i = 0; i < pointsToEncode.Count; i++)
        {
            ntsPoints[i] = new NtsPoint(pointsToEncode[i].Lat, pointsToEncode[i].Lon);
        }

        var collection = new NtsGeometryCollection(ntsPoints);
        var writer = new WKBWriter(NetTopologySuite.IO.ByteOrder.LittleEndian);
        return writer.Write(collection);
    }

    private static bool IsValidLatLon(double lat, double lon) =>
        !double.IsNaN(lat) && !double.IsNaN(lon) &&
        !double.IsInfinity(lat) && !double.IsInfinity(lon) &&
        lat is >= -85.0511 and <= 85.0511 &&
        lon is >= -180.0 and <= 180.0;
}