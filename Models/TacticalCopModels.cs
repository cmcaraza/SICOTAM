namespace SICOTAM.Models;


public enum OwnPositionVisualState
{
    Silent,        // Verde táctico (#22C55E) + contorno negro -> BFT OFF (solo local)
    Transmitting,  // Azul eléctrico (#0EA5E9) + halo azul -> BFT ON transmitiendo
    Alert          // Rojo fosforescente (#FF2A4B) + anillo punteado -> Sin fix (>20s), solo RED o sin enlace
}
public enum TacticalObjectKind
{
    Track,
    Poi,
    Aoi
}

public enum CopSummaryTab
{
    Tracks,
    Pois,
    Aois
}

public enum DrawingObjectMode
{
    Track,
    Poi,
    Aoi
}

public enum AoiShapeKind
{
    Circle,
    Polygon,
    Polyline
}

/// <summary>
/// Política doctrinal centralizada de Fase 6 (doble barrera UI + ViewModel/BD).
/// </summary>
public static class TacticalEditPolicy
{
    public const string LockedTrackClassName = "UNIDADPROPIA";

    /// <summary>
    /// Única clase de traza bloqueada en el editor y contra edición manual.
    /// </summary>
    public static bool IsLockedTrackClass(string? className) =>
        !string.IsNullOrWhiteSpace(className) &&
        string.Equals(className.Trim(), LockedTrackClassName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Bloquea edición exclusivamente a: (1) IsOwnUnit, (2) id_tactico presente en Mapa 3
    /// (Plan CSV / IPlanComnsRegistry) y (3) trazas con clase UNIDADPROPIA.
    /// Las demás trazas externas permanecen editables (incluyendo reclasificación entre
    /// DESCONOCIDO, NEUTRAL, HOSTIL, ENEMIGO y AMIGO).
    /// </summary>
    public static bool IsEditableTrack(bool isOwnUnit, string? className, bool existsInPlanRegistry) =>
        !isOwnUnit && !existsInPlanRegistry && !IsLockedTrackClass(className);

    /// <summary>
    /// Solo son editables AOIs de tipo CÍRCULO, POLÍGONO y POLILÍNEA (nunca RECTÁNGULO).
    /// </summary>
    public static bool TryResolveEditableAoiShape(string? areaTypeName, out AoiShapeKind shape)
    {
        string normalized = (areaTypeName ?? string.Empty).Trim().ToUpperInvariant();
        switch (normalized)
        {
            case "CIRCULO":
            case "CÍRCULO":
                shape = AoiShapeKind.Circle;
                return true;

            case "POLIGONO":
            case "POLÍGONO":
                shape = AoiShapeKind.Polygon;
                return true;

            case "POLILINEA":
            case "POLILÍNEA":
                shape = AoiShapeKind.Polyline;
                return true;

            default:
                shape = AoiShapeKind.Circle;
                return false;
        }
    }

    public static bool IsEditableAoiType(string? areaTypeName) =>
        TryResolveEditableAoiShape(areaTypeName, out _);
}

public sealed record CopTrackItem(
    string IdTacticoHex,
    string CallSign,
    string IdentityName,
    string ClassName,
    string DimBatName,
    double Latitude,
    double Longitude,
    float Altitude,
    float Course,
    float Speed,
    int Mmsi,
    int Mod1,
    int Mod2,
    int Mod3,
    string Description,
    string AccentHex,
    bool IsFriendly,
    bool IsRestored,
    bool IsManual,
    bool IsTransmitted,
    long ReceivedUtcMs,
    bool IsOwnUnit = false,
    OwnPositionVisualState OwnVisualState = OwnPositionVisualState.Silent,
    string SenderName = "")
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(CallSign)
        ? $"TRK-{IdTacticoHex[..Math.Min(6, IdTacticoHex.Length)]}"
        : CallSign;

    public string Subtitle => $"{IdentityName} · {DimBatName} · {ClassName}";

    public string SourceBadge => IsOwnUnit
        ? (OwnVisualState switch
        {
            OwnPositionVisualState.Transmitting => "PROPIA · BFT",
            OwnPositionVisualState.Alert => "PROPIA · ALERTA",
            _ => "PROPIA"
        })
        : (IsManual ? (IsTransmitted ? "MANUAL · TX" : "MANUAL") : "ITDL");
}

public sealed record CopPoiItem(
    string IdTacticoHex,
    string Name,
    string ClassName,
    double Latitude,
    double Longitude,
    float Altitude,
    string Description,
    string AccentHex,
    bool IsRestored,
    bool IsManual,
    bool IsTransmitted,
    long UpdatedUtcMs,
    string SenderName = "")
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Name)
        ? $"POI-{IdTacticoHex[..Math.Min(6, IdTacticoHex.Length)]}"
        : Name;

    public string Subtitle => $"{ClassName} · {Latitude:F4}, {Longitude:F4}";

    public string SourceBadge => IsManual
        ? (IsTransmitted ? "MANUAL · TX" : "MANUAL")
        : "ITDL";

    public bool CanEdit => true;
}

public sealed record CopAoiItem(
    string IdTacticoHex,
    string ClassName,
    string AreaTypeName,
    int PointsCount,
    float MinAlt,
    float MaxAlt,
    float RadiusKm,
    byte[] WkbGeometry,
    double CenterLatitude,
    double CenterLongitude,
    string Description,
    string AccentHex,
    bool IsRestored,
    bool IsManual,
    bool IsTransmitted,
    long UpdatedUtcMs,
    string SenderName = "")
{
    public string DisplayTitle => ClassName;
    public string Subtitle => $"{AreaTypeName} · Alt {MinAlt:F0}-{MaxAlt:F0} ft";

    public string SourceBadge => IsManual
        ? (IsTransmitted ? "MANUAL · TX" : "MANUAL")
        : "ITDL";

    public bool CanEdit => TacticalEditPolicy.IsEditableAoiType(AreaTypeName);
}

public sealed record TacticalSelectionCard(
    TacticalObjectKind Kind,
    string IdTacticoHex,
    string Title,
    string ClassificationLine,
    string SourceBadge,
    string CoordinatesLine,
    string TelemetryLine,
    string Description,
    string AccentHex,
    double TargetLatitude,
    double TargetLongitude,
    bool CanShowTrail,
    string AuthorLine = "",
    bool IsOwnUnit = false,
    bool CanConfirmRx = false,
    bool CanEdit = false)
{
    public bool HasAuthor => !string.IsNullOrWhiteSpace(AuthorLine);
}
