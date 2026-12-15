using Mapsui.Styles;
using SICOTAM.Models;
using MapBrush = Mapsui.Styles.Brush;
using MapColor = Mapsui.Styles.Color;
using MapFont = Mapsui.Styles.Font;

namespace SICOTAM.Mapping;

public static class TacticalSymbologyFactory
{
    // Resolución máxima (m/px) para mostrar etiquetas de POIs/AOIs y evitar saturación al alejar el mapa
    private const double DetailLabelMaxResolution = 2500.0;

    public static (MapColor Fill, string AccentHex, bool IsFriendly) ResolveTrackColors(
        string identityName,
        string className)
    {
        string id = (identityName ?? string.Empty).Trim().ToUpperInvariant();
        string cls = (className ?? string.Empty).Trim().ToUpperInvariant();

        if (id == "AMIGO" || cls is "UNIDADPROPIA" or "AMIGO" or "FRIENDLY" or "POSIBLE AMIGO")
            return (new MapColor(56, 189, 248, 235), "#38BDF8", true);

        if (id is "HOSTIL" or "ENEMIGO" || cls is "HOSTILE" or "BANDIT" or "VAMPIRE" or "VUELO CLANDESTINO")
            return (new MapColor(239, 68, 68, 235), "#EF4444", false);

        if (id == "NEUTRAL" || cls == "NEUTRAL")
            return (new MapColor(34, 197, 94, 235), "#22C55E", false);

        return (new MapColor(250, 204, 21, 235), "#FACC15", false);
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
        var (fillColor, _, isFriendly) = ResolveTrackColors(track.IdentityName, track.ClassName);
        int alpha = track.IsRestored ? 150 : 235;
        var effectiveFill = new MapColor(fillColor.R, fillColor.G, fillColor.B, alpha);

        string dim = (track.DimBatName ?? string.Empty).Trim().ToUpperInvariant();
        SymbolType symbolType = dim switch
        {
            "AIRE" => SymbolType.Triangle,
            "MAR" => SymbolType.Ellipse,
            _ => SymbolType.Rectangle
        };

        var symbol = new SymbolStyle
        {
            SymbolType = symbolType,
            SymbolScale = dim == "AIRE" ? 0.58 : 0.52,
            SymbolRotation = dim == "AIRE" ? track.Course : 0,
            RotateWithMap = dim == "AIRE",
            Fill = new MapBrush(effectiveFill),
            Outline = new Pen(new MapColor(15, 23, 42, 255), 2.2)
        };

        // Las tropas amigas conservan su CallSign siempre visible (anti-fratricidio)
        bool shouldDrawLabel = isFriendly || showLabels;
        if (!shouldDrawLabel)
            return [symbol];

        var label = new LabelStyle
        {
            Text = track.DisplayTitle,
            ForeColor = MapColor.White,
            BackColor = new MapBrush(new MapColor(11, 18, 32, 215)),
            Font = new MapFont { Size = 11, Bold = true },
            Offset = new Offset(0, -20),
            HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
            VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
            MaxVisible = isFriendly ? double.MaxValue : DetailLabelMaxResolution
        };

        return [symbol, label];
    }

    public static IStyle[] CreatePoiStyles(CopPoiItem poi, bool showLabels)
    {
        var (fillColor, _) = ResolvePoiColors(poi.ClassName);
        int alpha = poi.IsRestored ? 160 : 240;

        var symbol = new SymbolStyle
        {
            SymbolType = SymbolType.Ellipse,
            SymbolScale = 0.48,
            Fill = new MapBrush(new MapColor(fillColor.R, fillColor.G, fillColor.B, alpha)),
            Outline = new Pen(MapColor.White, 2.0)
        };

        if (!showLabels)
            return [symbol];

        var label = new LabelStyle
        {
            Text = poi.DisplayTitle,
            ForeColor = new MapColor(248, 250, 252, 255),
            BackColor = new MapBrush(new MapColor(11, 18, 32, 210)),
            Font = new MapFont { Size = 10, Bold = true },
            Offset = new Offset(0, -18),
            HorizontalAlignment = LabelStyle.HorizontalAlignmentEnum.Center,
            VerticalAlignment = LabelStyle.VerticalAlignmentEnum.Bottom,
            MaxVisible = DetailLabelMaxResolution
        };

        return [symbol, label];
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
            ? new MapColor(56, 189, 248, 200)
            : new MapColor(250, 204, 21, 200);

        return new VectorStyle
        {
            Line = new Pen(color, 2.5) { PenStyle = PenStyle.Dash }
        };
    }
}