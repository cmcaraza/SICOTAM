using Mapsui.Styles;
using SICOTAM.Models;
using MapBrush = Mapsui.Styles.Brush;
using MapColor = Mapsui.Styles.Color;
using MapFont = Mapsui.Styles.Font;

namespace SICOTAM.Mapping;

public static class TacticalSymbologyFactory
{
    private const double DetailLabelMaxResolution = 2500.0;

    public static (MapColor Fill, string AccentHex, bool IsFriendly) ResolveTrackColors(
        string identityName,
        string className)
    {
        TacticalAffiliation affiliation = MilStd2525SymbolProvider.ResolveAffiliation(identityName, className);

        return affiliation switch
        {
            TacticalAffiliation.Friendly => (new MapColor(128, 224, 255, 240), "#80E0FF", true),
            TacticalAffiliation.Hostile => (new MapColor(255, 128, 128, 240), "#FF8080", false),
            TacticalAffiliation.Enemy => (new MapColor(220, 38, 38, 245), "#DC2626", false),
            TacticalAffiliation.Neutral => (new MapColor(170, 255, 170, 240), "#AAFFAA", false),
            _ => (new MapColor(255, 255, 128, 240), "#FFFF80", false)
        };
    }

    public static (MapColor Fill, string AccentHex) ResolvePoiColors(string poiClassName)
    {
        string cls = (poiClassName ?? string.Empty).Trim().ToUpperInvariant();

        return cls switch
        {
            "PRIORIDAD 1" => (new MapColor(239, 68, 68, 240), "#EF4444"),
            "PRIORIDAD 2" => (new MapColor(249, 115, 22, 240), "#F97316"),
            "PRIORIDAD 3" => (new MapColor(234, 179, 8, 240), "#EAB308"),
            "BLOQUEO" => (new MapColor(220, 38, 38, 245), "#DC2626"),
            _ => (new MapColor(56, 189, 248, 235), "#38BDF8")
        };
    }

    public static (MapColor Stroke, MapColor Fill, string AccentHex) ResolveAoiColors(string aoiClassName)
    {
        string cls = (aoiClassName ?? string.Empty).Trim().ToUpperInvariant();

        if (cls.Contains("INCENDIO"))
            return (new MapColor(239, 68, 68, 235), new MapColor(239, 68, 68, 46), "#EF4444");

        if (cls.Contains("INUNDACION") || cls.Contains("INUNDACIÓN"))
            return (new MapColor(6, 182, 212, 235), new MapColor(6, 182, 212, 46), "#06B6D4");

        if (cls.Contains("PLANTIO") || cls.Contains("PLANTÍO"))
            return (new MapColor(132, 204, 22, 235), new MapColor(132, 204, 22, 46), "#84CC16");

        if (cls.Contains("DEFENSA") || cls.Contains("VIGILANCIA"))
            return (new MapColor(59, 130, 246, 235), new MapColor(59, 130, 246, 44), "#3B82F6");

        if (cls.Contains("CAMPAMENTO") || cls.Contains("ADIESTRAMIENTO"))
            return (new MapColor(249, 115, 22, 235), new MapColor(249, 115, 22, 46), "#F97316");

        return (new MapColor(250, 204, 21, 235), new MapColor(250, 204, 21, 44), "#FACC15");
    }

    public static IStyle[] CreateTrackStyles(CopTrackItem track, bool showLabels)
    {
        if (track.IsOwnUnit)
        {
            var ownIcon = new ImageStyle
            {
                Image = MilStd2525SymbolProvider.GetOwnPositionSvgUri(track.OwnVisualState),
                SymbolScale = 0.70,
                SymbolRotation = track.Course,
                RotateWithMap = true,
                Opacity = track.IsRestored ? 0.75f : 1.0f
            };

            MapColor labelColor = track.OwnVisualState switch
            {
                OwnPositionVisualState.Transmitting => new MapColor(56, 189, 248, 255),
                OwnPositionVisualState.Alert => new MapColor(255, 77, 109, 255),
                _ => new MapColor(74, 222, 128, 255)
            };

            var ownLabel = new LabelStyle
            {
                Text = track.DisplayTitle,
                ForeColor = labelColor,
                BackColor = new MapBrush(new MapColor(7, 11, 18, 230)),
                Font = new MapFont { Size = 11, Bold = true },
                Offset = new Offset(0, -26),
                HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
                VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
                MaxVisible = double.MaxValue
            };

            return [ownIcon, ownLabel];
        }

        TacticalAffiliation affiliation = MilStd2525SymbolProvider.ResolveAffiliation(
            track.IdentityName,
            track.ClassName);

        TacticalBattleDimension dimension = MilStd2525SymbolProvider.ResolveDimension(track.DimBatName);
        string svgUri = MilStd2525SymbolProvider.GetTrackSvgUri(affiliation, dimension);

        var iconStyle = new ImageStyle
        {
            Image = svgUri,
            SymbolScale = 0.62,
            SymbolRotation = 0,
            RotateWithMap = false,
            Opacity = track.IsRestored ? 0.68f : 1.0f
        };

        bool isFriendly = affiliation == TacticalAffiliation.Friendly;
        bool shouldDrawLabel = isFriendly || showLabels;
        if (!shouldDrawLabel)
            return [iconStyle];

        var label = new LabelStyle
        {
            Text = track.DisplayTitle,
            ForeColor = MapColor.White,
            BackColor = new MapBrush(new MapColor(11, 18, 32, 215)),
            Font = new MapFont { Size = 11, Bold = true },
            Offset = new Offset(0, -24),
            HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
            VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
            MaxVisible = isFriendly ? double.MaxValue : DetailLabelMaxResolution
        };

        return [iconStyle, label];
    }

    public static IStyle[] CreatePoiStyles(CopPoiItem poi, bool showLabels)
    {
        var (_, accentHex) = ResolvePoiColors(poi.ClassName);
        string svgUri = MilStd2525SymbolProvider.GetPoiSvgUri(poi.ClassName, accentHex);

        var iconStyle = new ImageStyle
        {
            Image = svgUri,
            SymbolScale = 0.54,
            SymbolRotation = 0,
            RotateWithMap = false,
            Opacity = poi.IsRestored ? 0.72f : 1.0f
        };

        if (!showLabels)
            return [iconStyle];

        var label = new LabelStyle
        {
            Text = poi.DisplayTitle,
            ForeColor = new MapColor(248, 250, 252, 255),
            BackColor = new MapBrush(new MapColor(11, 18, 32, 210)),
            Font = new MapFont { Size = 10, Bold = true },
            Offset = new Offset(0, -22),
            HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
            VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
            MaxVisible = DetailLabelMaxResolution
        };

        return [iconStyle, label];
    }

    public static IStyle[] CreateAoiStyles(CopAoiItem aoi, bool showLabels)
    {
        var (strokeColor, fillColor, _) = ResolveAoiColors(aoi.ClassName);

        var vector = new VectorStyle
        {
            Fill = new MapBrush(fillColor),
            Outline = new Pen(strokeColor, 2.5),
            Line = new Pen(strokeColor, 3.0)
        };

        if (!showLabels)
            return [vector];

        var label = new LabelStyle
        {
            Text = aoi.DisplayTitle,
            ForeColor = strokeColor,
            BackColor = new MapBrush(new MapColor(11, 18, 32, 195)),
            Font = new MapFont { Size = 10, Bold = true },
            HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
            VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Center,
            MaxVisible = DetailLabelMaxResolution
        };

        return [vector, label];
    }

    public static IStyle CreateTrailStyle(bool isFriendly)
    {
        var color = isFriendly
            ? new MapColor(128, 224, 255, 210)
            : new MapColor(250, 204, 21, 210);

        return new VectorStyle
        {
            Line = new Pen(color, 2.5) { PenStyle = PenStyle.Dash }
        };
    }

    public static IStyle CreateOwnTrailStyle()
    {
        return new VectorStyle
        {
            Line = new Pen(new MapColor(34, 211, 238, 225), 3.2)
        };
    }
}