using System.Collections.Concurrent;
using SICOTAM.Models;

namespace SICOTAM.Mapping;

public enum TacticalAffiliation
{
    Friendly,
    Hostile,
    Enemy,
    Neutral,
    Unknown
}

public enum TacticalBattleDimension
{
    Air,
    Sea,
    Land
}

public static class MilStd2525SymbolProvider
{
    private static readonly ConcurrentDictionary<string, string> TrackSvgCache =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, string> PoiSvgCache =
        new(StringComparer.Ordinal);

    private static readonly string OwnSilentSvgUri = "svg-content://" + BuildOwnPositionSvg(OwnPositionVisualState.Silent);
    private static readonly string OwnTransmittingSvgUri = "svg-content://" + BuildOwnPositionSvg(OwnPositionVisualState.Transmitting);
    private static readonly string OwnAlertSvgUri = "svg-content://" + BuildOwnPositionSvg(OwnPositionVisualState.Alert);

    public static string GetOwnPositionSvgUri(OwnPositionVisualState state = OwnPositionVisualState.Silent) => state switch
    {
        OwnPositionVisualState.Transmitting => OwnTransmittingSvgUri,
        OwnPositionVisualState.Alert => OwnAlertSvgUri,
        _ => OwnSilentSvgUri
    };

    public static TacticalAffiliation ResolveAffiliation(string? identityName, string? className)
    {
        string id = (identityName ?? string.Empty).Trim().ToUpperInvariant();
        switch (id)
        {
            case "AMIGO":
            case "FRIENDLY":
            case "ERIEYE":
                return TacticalAffiliation.Friendly;

            case "ENEMIGO":
            case "ENEMY":
                return TacticalAffiliation.Enemy;

            case "HOSTIL":
            case "HOSTILE":
                return TacticalAffiliation.Hostile;

            case "NEUTRAL":
                return TacticalAffiliation.Neutral;

            case "DESCONOCIDO":
            case "UNKNOWN":
            case "UNKNOW":
                return TacticalAffiliation.Unknown;
        }

        string cls = (className ?? string.Empty).Trim().ToUpperInvariant();
        if (cls is "UNIDADPROPIA" or "AMIGO" or "FRIENDLY" or "POSIBLE AMIGO")
            return TacticalAffiliation.Friendly;

        if (cls is "HOSTILE" or "BANDIT" or "VAMPIRE" or "VUELO CLANDESTINO")
            return TacticalAffiliation.Hostile;

        if (cls == "NEUTRAL")
            return TacticalAffiliation.Neutral;

        return TacticalAffiliation.Unknown;
    }

    public static TacticalBattleDimension ResolveDimension(string? dimBatName)
    {
        string dim = (dimBatName ?? string.Empty).Trim().ToUpperInvariant();
        return dim switch
        {
            "AIRE" or "AIR" => TacticalBattleDimension.Air,
            "MAR" or "SEA" or "SUPERFICIE" => TacticalBattleDimension.Sea,
            _ => TacticalBattleDimension.Land
        };
    }

    public static string GetTrackSvgUri(TacticalAffiliation affiliation, TacticalBattleDimension dimension)
    {
        string key = $"{affiliation}|{dimension}";
        return TrackSvgCache.GetOrAdd(key, _ => "svg-content://" + BuildTrackSvg(affiliation, dimension));
    }

    public static string GetPoiSvgUri(string? poiClassName, string fillHex)
    {
        string normalized = (poiClassName ?? string.Empty).Trim().ToUpperInvariant();
        bool isBlock = normalized == "BLOQUEO";
        string key = $"{(isBlock ? "BLK" : "PIN")}|{fillHex}";

        return PoiSvgCache.GetOrAdd(key, _ =>
            "svg-content://" + (isBlock ? BuildBlockPoiSvg(fillHex) : BuildPinPoiSvg(fillHex)));
    }

    private static string BuildTrackSvg(TacticalAffiliation affiliation, TacticalBattleDimension dimension)
    {
        string fillHex = affiliation switch
        {
            TacticalAffiliation.Friendly => "#80E0FF",
            TacticalAffiliation.Hostile => "#FF8080",
            TacticalAffiliation.Enemy => "#DC2626",
            TacticalAffiliation.Neutral => "#AAFFAA",
            _ => "#FFFF80"
        };

        string glyphColor = affiliation == TacticalAffiliation.Enemy ? "#FEF2F2" : "#0B1220";
        string frameMarkup = BuildFrameMarkup(affiliation, dimension, fillHex);
        string glyphMarkup = BuildDomainGlyphMarkup(dimension, glyphColor);

        return
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
            frameMarkup +
            glyphMarkup +
            "</svg>";
    }

    private static string BuildFrameMarkup(
        TacticalAffiliation affiliation,
        TacticalBattleDimension dimension,
        string fillHex)
    {
        const string border = "#0B1220";

        return (affiliation, dimension) switch
        {
            (TacticalAffiliation.Friendly, TacticalBattleDimension.Air) =>
                $"<path d=\"M 12,52 L 12,30 A 20,20 0 0,1 52,30 L 52,52 Z\" fill=\"{fillHex}\"/>" +
                $"<path d=\"M 12,52 L 12,30 A 20,20 0 0,1 52,30 L 52,52\" fill=\"none\" stroke=\"{border}\" stroke-width=\"3.6\" stroke-linecap=\"round\"/>",

            (TacticalAffiliation.Friendly, TacticalBattleDimension.Sea) =>
                $"<circle cx=\"32\" cy=\"32\" r=\"21\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.6\"/>",

            (TacticalAffiliation.Friendly, TacticalBattleDimension.Land) =>
                $"<rect x=\"8\" y=\"15\" width=\"48\" height=\"34\" rx=\"2\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.6\"/>",

            (TacticalAffiliation.Hostile, TacticalBattleDimension.Air) =>
                $"<path d=\"M 12,52 L 12,28 L 32,8 L 52,28 L 52,52 Z\" fill=\"{fillHex}\"/>" +
                $"<path d=\"M 12,52 L 12,28 L 32,8 L 52,28 L 52,52\" fill=\"none\" stroke=\"{border}\" stroke-width=\"3.6\" stroke-linecap=\"round\" stroke-linejoin=\"miter\"/>",

            (TacticalAffiliation.Hostile, _) =>
                $"<polygon points=\"32,6 58,32 32,58 6,32\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.6\" stroke-linejoin=\"miter\"/>",

            (TacticalAffiliation.Enemy, TacticalBattleDimension.Air) =>
                $"<path d=\"M 12,52 L 12,28 L 32,8 L 52,28 L 52,52 Z\" fill=\"{fillHex}\"/>" +
                $"<path d=\"M 12,52 L 12,28 L 32,8 L 52,28 L 52,52\" fill=\"none\" stroke=\"{border}\" stroke-width=\"3.8\" stroke-linecap=\"round\" stroke-linejoin=\"miter\"/>" +
                "<path d=\"M 17,50 L 17,30 L 32,15 L 47,30 L 47,50\" fill=\"none\" stroke=\"#FEF2F2\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"miter\"/>",

            (TacticalAffiliation.Enemy, _) =>
                $"<polygon points=\"32,6 58,32 32,58 6,32\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.8\" stroke-linejoin=\"miter\"/>" +
                "<polygon points=\"32,12 52,32 32,52 12,32\" fill=\"none\" stroke=\"#FEF2F2\" stroke-width=\"1.8\" stroke-linejoin=\"miter\"/>",

            (TacticalAffiliation.Neutral, TacticalBattleDimension.Air) =>
                $"<path d=\"M 12,52 L 12,13 L 52,13 L 52,52 Z\" fill=\"{fillHex}\"/>" +
                $"<path d=\"M 12,52 L 12,13 L 52,13 L 52,52\" fill=\"none\" stroke=\"{border}\" stroke-width=\"3.6\" stroke-linecap=\"round\" stroke-linejoin=\"miter\"/>",

            (TacticalAffiliation.Neutral, _) =>
                $"<rect x=\"11\" y=\"11\" width=\"42\" height=\"42\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.6\"/>",

            (TacticalAffiliation.Unknown, TacticalBattleDimension.Air) =>
                $"<path d=\"M 16,50 C 6,45 6,25 19,23 C 19,9 45,9 45,23 C 58,25 58,45 48,50 Z\" fill=\"{fillHex}\"/>" +
                $"<path d=\"M 16,50 C 6,45 6,25 19,23 C 19,9 45,9 45,23 C 58,25 58,45 48,50\" fill=\"none\" stroke=\"{border}\" stroke-width=\"3.6\" stroke-linecap=\"round\"/>",

            _ =>
                $"<path d=\"M 20,20 C 20,6 44,6 44,20 C 58,20 58,44 44,44 C 44,58 20,58 20,44 C 6,44 6,20 20,20 Z\" fill=\"{fillHex}\" stroke=\"{border}\" stroke-width=\"3.6\"/>"
        };
    }

    private static string BuildDomainGlyphMarkup(TacticalBattleDimension dimension, string color)
    {
        return dimension switch
        {
            TacticalBattleDimension.Air =>
                $"<path d=\"M 32,23 L 34.5,31 L 43,34 L 43,36.5 L 34.5,35.5 L 33.8,41.5 L 37.5,43.5 L 37.5,45.5 L 32,44.2 L 26.5,45.5 L 26.5,43.5 L 30.2,41.5 L 29.5,35.5 L 21,36.5 L 21,34 L 29.5,31 Z\" fill=\"{color}\"/>",

            TacticalBattleDimension.Sea =>
                $"<path d=\"M 19,34 L 24,34 L 26,28 L 38,28 L 40,34 L 45,34 L 41.5,40.5 L 22.5,40.5 Z\" fill=\"{color}\"/>" +
                $"<rect x=\"30.5\" y=\"23\" width=\"3\" height=\"5\" fill=\"{color}\"/>",

            _ =>
                $"<line x1=\"21\" y1=\"39\" x2=\"43\" y2=\"39\" stroke=\"{color}\" stroke-width=\"3.2\" stroke-linecap=\"round\"/>" +
                $"<path d=\"M 25,34 L 32,24 L 39,34 Z\" fill=\"{color}\"/>"
        };
    }

    private static string BuildPinPoiSvg(string fillHex)
    {
        return
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
            $"<path d=\"M 32,6 C 20,6 12,15 12,26 C 12,39 32,58 32,58 C 32,58 52,39 52,26 C 52,15 44,6 32,6 Z\" fill=\"{fillHex}\" stroke=\"#0B1220\" stroke-width=\"3.5\" stroke-linejoin=\"round\"/>" +
            "<circle cx=\"32\" cy=\"25\" r=\"7.5\" fill=\"#F8FAFC\" stroke=\"#0B1220\" stroke-width=\"2.2\"/>" +
            "</svg>";
    }

    private static string BuildBlockPoiSvg(string fillHex)
    {
        return
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
            $"<polygon points=\"22,8 42,8 56,22 56,42 42,56 22,56 8,42 8,22\" fill=\"{fillHex}\" stroke=\"#0B1220\" stroke-width=\"3.5\"/>" +
            "<line x1=\"22\" y1=\"22\" x2=\"42\" y2=\"42\" stroke=\"#F8FAFC\" stroke-width=\"4.5\" stroke-linecap=\"round\"/>" +
            "<line x1=\"42\" y1=\"22\" x2=\"22\" y2=\"42\" stroke=\"#F8FAFC\" stroke-width=\"4.5\" stroke-linecap=\"round\"/>" +
            "</svg>";
    }

    private static string BuildOwnPositionSvg(OwnPositionVisualState state)
    {
        return state switch
        {
            // BFT ACTIVO (TX): Azul eléctrico brillante con halo de emisión
            OwnPositionVisualState.Transmitting =>
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
                "<circle cx=\"32\" cy=\"34\" r=\"24\" fill=\"#0EA5E9\" fill-opacity=\"0.24\" stroke=\"#0284C7\" stroke-width=\"2.4\"/>" +
                "<polygon points=\"32,5 54,54 32,43 10,54\" fill=\"#0EA5E9\" stroke=\"#0B1220\" stroke-width=\"3.8\" stroke-linejoin=\"round\"/>" +
                "<polygon points=\"32,14 44,44 32,37 20,44\" fill=\"#E0F2FE\" fill-opacity=\"0.95\"/>" +
                "</svg>",

            // ALERTA / ESPERA (Sin GNSS >20s o Sin Enlace): Rojo fosforescente con anillo punteado
            OwnPositionVisualState.Alert =>
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
                "<circle cx=\"32\" cy=\"34\" r=\"24\" fill=\"#FF2A4B\" fill-opacity=\"0.22\" stroke=\"#FF2A4B\" stroke-width=\"2.6\" stroke-dasharray=\"6,4\"/>" +
                "<polygon points=\"32,5 54,54 32,43 10,54\" fill=\"#FF2A4B\" stroke=\"#0B1220\" stroke-width=\"3.8\" stroke-linejoin=\"round\"/>" +
                "<polygon points=\"32,14 44,44 32,37 20,44\" fill=\"#FFE4E6\" fill-opacity=\"0.95\"/>" +
                "</svg>",

            // SILENCIO (BFT OFF / Solo local): Verde táctico vivo con halo negro (alto contraste en mapa claro)
            _ =>
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\">" +
                "<circle cx=\"32\" cy=\"34\" r=\"23\" fill=\"#0B1220\" fill-opacity=\"0.22\" stroke=\"#0B1220\" stroke-width=\"2.2\" stroke-opacity=\"0.78\"/>" +
                "<polygon points=\"32,5 54,54 32,43 10,54\" fill=\"#22C55E\" stroke=\"#0B1220\" stroke-width=\"3.8\" stroke-linejoin=\"round\"/>" +
                "<polygon points=\"32,14 44,44 32,37 20,44\" fill=\"#DCFCE7\" fill-opacity=\"0.92\"/>" +
                "</svg>"
        };
    }
}