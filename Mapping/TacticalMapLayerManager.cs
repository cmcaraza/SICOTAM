using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;
using SICOTAM.Models;
using SICOTAM.Protocol;
using MapBrush = Mapsui.Styles.Brush;
using MapColor = Mapsui.Styles.Color;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsLineString = NetTopologySuite.Geometries.LineString;
using NtsLinearRing = NetTopologySuite.Geometries.LinearRing;
using NtsPolygon = NetTopologySuite.Geometries.Polygon;

namespace SICOTAM.Mapping;

public sealed class TacticalMapLayerManager
{
    public const string FeatureKindKey = "cop_kind";
    public const string FeatureIdKey = "cop_id";

    public MemoryLayer AoisLayer { get; }
    public MemoryLayer DraftLayer { get; }
    public MemoryLayer TrailsLayer { get; }
    public MemoryLayer PoisLayer { get; }
    public MemoryLayer TracksLayer { get; }

    /// <summary>
    /// Orden de prioridad al tocar en el mapa: primero Tracks, luego POIs y finalmente AOIs.
    /// </summary>
    public IReadOnlyList<ILayer> InteractiveLayers { get; }

    public MemoryLayer OwnTrailLayer { get; }

    public TacticalMapLayerManager()
    {
        AoisLayer = new MemoryLayer("Tactical_AOIs") { Style = null };
        DraftLayer = new MemoryLayer("Tactical_Draft") { Style = null };
        TrailsLayer = new MemoryLayer("Tactical_Trails") { Style = null };
        PoisLayer = new MemoryLayer("Tactical_POIs") { Style = null };
        TracksLayer = new MemoryLayer("Tactical_Tracks") { Style = null };
        OwnTrailLayer = new MemoryLayer("Tactical_OwnTrail") { Style = null };


        InteractiveLayers = [TracksLayer, PoisLayer, AoisLayer];
    }

    public void AttachToMap(Mapsui.Map map)
    {
        map.Layers.Add(AoisLayer);
        map.Layers.Add(DraftLayer);
        map.Layers.Add(TrailsLayer);
        map.Layers.Add(OwnTrailLayer);
        map.Layers.Add(PoisLayer);
        map.Layers.Add(TracksLayer);
    }

    public void UpdateTracks(IReadOnlyCollection<CopTrackItem> tracks, bool showLabels)
    {
        var features = new List<IFeature>(tracks.Count);

        foreach (var track in tracks.OrderBy(t => t.IsOwnUnit))
        {
            var (x, y) = SphericalMercator.FromLonLat(track.Longitude, track.Latitude);
            var feature = new PointFeature(new MPoint(x, y));
            feature[FeatureKindKey] = TacticalObjectKind.Track;
            feature[FeatureIdKey] = track.IdTacticoHex;

            foreach (var style in TacticalSymbologyFactory.CreateTrackStyles(track, showLabels))
            {
                feature.Styles.Add(style);
            }

            features.Add(feature);
        }

        TracksLayer.Features = features;
        TracksLayer.DataHasChanged();
    }

    public void UpdatePois(IReadOnlyCollection<CopPoiItem> pois, bool showLabels)
    {
        var features = new List<IFeature>(pois.Count);

        foreach (var poi in pois)
        {
            var (x, y) = SphericalMercator.FromLonLat(poi.Longitude, poi.Latitude);
            var feature = new PointFeature(new MPoint(x, y));
            feature[FeatureKindKey] = TacticalObjectKind.Poi;
            feature[FeatureIdKey] = poi.IdTacticoHex;

            foreach (var style in TacticalSymbologyFactory.CreatePoiStyles(poi, showLabels))
            {
                feature.Styles.Add(style);
            }

            features.Add(feature);
        }

        PoisLayer.Features = features;
        PoisLayer.DataHasChanged();
    }

    public void UpdateAois(IReadOnlyCollection<CopAoiItem> aois, bool showLabels)
    {
        var features = new List<IFeature>(aois.Count);

        foreach (var aoi in aois)
        {
            DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(
                aoi.WkbGeometry,
                aoi.AreaTypeName,
                aoi.RadiusKm);

            if (decoded is null)
                continue;

            var feature = new GeometryFeature(decoded.MercatorGeometry);
            feature[FeatureKindKey] = TacticalObjectKind.Aoi;
            feature[FeatureIdKey] = aoi.IdTacticoHex;

            foreach (var style in TacticalSymbologyFactory.CreateAoiStyles(aoi, showLabels))
            {
                feature.Styles.Add(style);
            }

            features.Add(feature);
        }

        AoisLayer.Features = features;
        AoisLayer.DataHasChanged();
    }

    public void UpdateDraftAoi(
        AoiShapeKind shape,
        IReadOnlyList<(double Lat, double Lon)> vertices,
        float radiusKm)
    {
        if (vertices is null || vertices.Count == 0)
        {
            ClearDraftAoi();
            return;
        }

        var features = new List<IFeature>(vertices.Count + 1);
        var draftStroke = new MapColor(56, 189, 248, 240);
        var draftFill = new MapColor(56, 189, 248, 48);

        var draftVectorStyle = new VectorStyle
        {
            Fill = new MapBrush(draftFill),
            Outline = new Pen(draftStroke, 2.5) { PenStyle = PenStyle.Dash },
            Line = new Pen(draftStroke, 3.0) { PenStyle = PenStyle.Dash }
        };

        if (shape == AoiShapeKind.Circle)
        {
            byte[]? circleWkb = WkbAoiEncoder.Encode(AoiShapeKind.Circle, [vertices[0]], out _, out _);
            if (circleWkb is not null)
            {
                float effectiveRadius = radiusKm > 0 ? radiusKm : 0.5f;
                DecodedAoiGeometry? decoded = WkbAoiDecoder.Decode(circleWkb, "CIRCULO", effectiveRadius);
                if (decoded is not null)
                {
                    var shapeFeature = new GeometryFeature(decoded.MercatorGeometry);
                    shapeFeature.Styles.Add(draftVectorStyle);
                    features.Add(shapeFeature);
                }
            }
        }
        else if (shape == AoiShapeKind.Polygon && vertices.Count >= 3)
        {
            var ringCoords = new NtsCoordinate[vertices.Count + 1];
            for (int i = 0; i < vertices.Count; i++)
            {
                var (mx, my) = SphericalMercator.FromLonLat(vertices[i].Lon, vertices[i].Lat);
                ringCoords[i] = new NtsCoordinate(mx, my);
            }
            ringCoords[vertices.Count] = new NtsCoordinate(ringCoords[0].X, ringCoords[0].Y);

            var polyFeature = new GeometryFeature(new NtsPolygon(new NtsLinearRing(ringCoords)));
            polyFeature.Styles.Add(draftVectorStyle);
            features.Add(polyFeature);
        }
        else if (vertices.Count >= 2)
        {
            var lineCoords = new NtsCoordinate[vertices.Count];
            for (int i = 0; i < vertices.Count; i++)
            {
                var (mx, my) = SphericalMercator.FromLonLat(vertices[i].Lon, vertices[i].Lat);
                lineCoords[i] = new NtsCoordinate(mx, my);
            }

            var lineFeature = new GeometryFeature(new NtsLineString(lineCoords));
            lineFeature.Styles.Add(draftVectorStyle);
            features.Add(lineFeature);
        }

        // Marcadores de vértices del borrador
        var vertexStyle = new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 0.34,
            Fill = new MapBrush(new MapColor(250, 204, 21, 245)),
            Outline = new Pen(new MapColor(11, 18, 32, 255), 2.0)
        };

        foreach (var v in vertices)
        {
            var (mx, my) = SphericalMercator.FromLonLat(v.Lon, v.Lat);
            var pointFeature = new PointFeature(new MPoint(mx, my));
            pointFeature.Styles.Add(vertexStyle);
            features.Add(pointFeature);
        }

        DraftLayer.Features = features;
        DraftLayer.DataHasChanged();
    }

    public void ClearDraftAoi()
    {
        DraftLayer.Features = Array.Empty<IFeature>();
        DraftLayer.DataHasChanged();
    }

    public void UpdateActiveTrail(IReadOnlyList<(double Lon, double Lat)> points, bool isFriendly)
    {
        if (points.Count < 2)
        {
            TrailsLayer.Features = Array.Empty<IFeature>();
            TrailsLayer.DataHasChanged();
            return;
        }

        NtsCoordinate[] coords = BuildSimplifiedMercatorTrail(points);
        if (coords.Length < 2)
        {
            TrailsLayer.Features = Array.Empty<IFeature>();
            TrailsLayer.DataHasChanged();
            return;
        }

        var trailFeature = new GeometryFeature(new NtsLineString(coords));
        trailFeature.Styles.Add(TacticalSymbologyFactory.CreateTrailStyle(isFriendly));

        TrailsLayer.Features = [trailFeature];
        TrailsLayer.DataHasChanged();
    }

    public void UpdateOwnTrail(IReadOnlyList<(double Lon, double Lat)> points)
    {
        if (points.Count < 2)
        {
            OwnTrailLayer.Features = Array.Empty<IFeature>();
            OwnTrailLayer.DataHasChanged();
            return;
        }

        NtsCoordinate[] coords = BuildSimplifiedMercatorTrail(points);
        if (coords.Length < 2)
        {
            OwnTrailLayer.Features = Array.Empty<IFeature>();
            OwnTrailLayer.DataHasChanged();
            return;
        }

        var trailFeature = new GeometryFeature(new NtsLineString(coords));
        trailFeature.Styles.Add(TacticalSymbologyFactory.CreateOwnTrailStyle());

        OwnTrailLayer.Features = [trailFeature];
        OwnTrailLayer.DataHasChanged();
    }

    private static NtsCoordinate[] BuildSimplifiedMercatorTrail(IReadOnlyList<(double Lon, double Lat)> points)
    {
        var raw = new NtsCoordinate[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var (x, y) = SphericalMercator.FromLonLat(points[i].Lon, points[i].Lat);
            raw[i] = new NtsCoordinate(x, y);
        }

        return SimplifyDouglasPeucker(raw, ItdlConstants.TrailSimplificationToleranceMeters);
    }

    /// <summary>
    /// Simplificación iterativa Ramer-Douglas-Peucker en memoria (metros Mercator)
    /// para renderizar recorridos completos de misión sin degradar el mapa ni alterar la BD.
    /// </summary>
    private static NtsCoordinate[] SimplifyDouglasPeucker(NtsCoordinate[] coords, double toleranceMeters)
    {
        int n = coords.Length;
        if (n <= 2 || toleranceMeters <= 0.0)
            return coords;

        double toleranceSq = toleranceMeters * toleranceMeters;
        var keep = new bool[n];
        keep[0] = true;
        keep[n - 1] = true;

        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, n - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end - start <= 1)
                continue;

            double maxDistSq = -1.0;
            int maxIndex = -1;

            NtsCoordinate a = coords[start];
            NtsCoordinate b = coords[end];

            for (int i = start + 1; i < end; i++)
            {
                double distSq = PerpendicularDistanceSquared(coords[i], a, b);
                if (distSq > maxDistSq)
                {
                    maxDistSq = distSq;
                    maxIndex = i;
                }
            }

            if (maxIndex > start && maxDistSq > toleranceSq)
            {
                keep[maxIndex] = true;
                stack.Push((start, maxIndex));
                stack.Push((maxIndex, end));
            }
        }

        var simplified = new List<NtsCoordinate>(n);
        for (int i = 0; i < n; i++)
        {
            if (keep[i])
                simplified.Add(coords[i]);
        }

        return simplified.ToArray();
    }

    private static double PerpendicularDistanceSquared(NtsCoordinate p, NtsCoordinate a, NtsCoordinate b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = (dx * dx) + (dy * dy);

        if (lenSq <= 1e-9)
        {
            double px = p.X - a.X;
            double py = p.Y - a.Y;
            return (px * px) + (py * py);
        }

        double t = (((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lenSq;
        t = Math.Clamp(t, 0.0, 1.0);

        double projX = a.X + (t * dx);
        double projY = a.Y + (t * dy);
        double diffX = p.X - projX;
        double diffY = p.Y - projY;
        return (diffX * diffX) + (diffY * diffY);
    }



    public void ClearAll()
    {
        AoisLayer.Features = Array.Empty<IFeature>();
        DraftLayer.Features = Array.Empty<IFeature>();
        TrailsLayer.Features = Array.Empty<IFeature>();
        PoisLayer.Features = Array.Empty<IFeature>();
        TracksLayer.Features = Array.Empty<IFeature>();

        AoisLayer.DataHasChanged();
        DraftLayer.DataHasChanged();
        TrailsLayer.DataHasChanged();
        PoisLayer.DataHasChanged();
        TracksLayer.DataHasChanged();
        OwnTrailLayer.Features = Array.Empty<IFeature>();
        OwnTrailLayer.DataHasChanged();

    }
}