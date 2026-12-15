using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using SICOTAM.Models;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsLineString = NetTopologySuite.Geometries.LineString;

namespace SICOTAM.Mapping;

public sealed class TacticalMapLayerManager
{
    public const string FeatureKindKey = "cop_kind";
    public const string FeatureIdKey = "cop_id";

    public MemoryLayer AoisLayer { get; }
    public MemoryLayer TrailsLayer { get; }
    public MemoryLayer PoisLayer { get; }
    public MemoryLayer TracksLayer { get; }

    /// <summary>
    /// Orden de prioridad al tocar en el mapa: primero Tracks, luego POIs y finalmente AOIs.
    /// </summary>
    public IReadOnlyList<ILayer> InteractiveLayers { get; }

    public TacticalMapLayerManager()
    {
        AoisLayer = new MemoryLayer("Tactical_AOIs") { Style = null };
        TrailsLayer = new MemoryLayer("Tactical_Trails") { Style = null };
        PoisLayer = new MemoryLayer("Tactical_POIs") { Style = null };
        TracksLayer = new MemoryLayer("Tactical_Tracks") { Style = null };

        InteractiveLayers = [TracksLayer, PoisLayer, AoisLayer];
    }

    public void AttachToMap(Mapsui.Map map)
    {
        map.Layers.Add(AoisLayer);
        map.Layers.Add(TrailsLayer);
        map.Layers.Add(PoisLayer);
        map.Layers.Add(TracksLayer);
    }

    public void UpdateTracks(IReadOnlyCollection<CopTrackItem> tracks, bool showLabels)
    {
        var features = new List<IFeature>(tracks.Count);

        foreach (var track in tracks)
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

    public void UpdateActiveTrail(IReadOnlyList<(double Lon, double Lat)> points, bool isFriendly)
    {
        if (points.Count < 2)
        {
            TrailsLayer.Features = Array.Empty<IFeature>();
            TrailsLayer.DataHasChanged();
            return;
        }

        var coords = new NtsCoordinate[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var (x, y) = SphericalMercator.FromLonLat(points[i].Lon, points[i].Lat);
            coords[i] = new NtsCoordinate(x, y);
        }

        var trailFeature = new GeometryFeature(new NtsLineString(coords));
        trailFeature.Styles.Add(TacticalSymbologyFactory.CreateTrailStyle(isFriendly));

        TrailsLayer.Features = [trailFeature];
        TrailsLayer.DataHasChanged();
    }

    public void ClearAll()
    {
        AoisLayer.Features = Array.Empty<IFeature>();
        TrailsLayer.Features = Array.Empty<IFeature>();
        PoisLayer.Features = Array.Empty<IFeature>();
        TracksLayer.Features = Array.Empty<IFeature>();

        AoisLayer.DataHasChanged();
        TrailsLayer.DataHasChanged();
        PoisLayer.DataHasChanged();
        TracksLayer.DataHasChanged();
    }
}