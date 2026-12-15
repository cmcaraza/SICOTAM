namespace SICOTAM.Models;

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
    long ReceivedUtcMs)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(CallSign)
        ? $"TRK-{IdTacticoHex[..Math.Min(6, IdTacticoHex.Length)]}"
        : CallSign;

    public string Subtitle => $"{IdentityName} · {DimBatName} · {ClassName}";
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
    long UpdatedUtcMs)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Name)
        ? $"POI-{IdTacticoHex[..Math.Min(6, IdTacticoHex.Length)]}"
        : Name;

    public string Subtitle => $"{ClassName} · {Latitude:F4}, {Longitude:F4}";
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
    long UpdatedUtcMs)
{
    public string DisplayTitle => ClassName;
    public string Subtitle => $"{AreaTypeName} · Alt {MinAlt:F0}-{MaxAlt:F0} ft";
}

public sealed record TacticalSelectionCard(
    TacticalObjectKind Kind,
    string IdTacticoHex,
    string Title,
    string ClassificationLine,
    string CoordinatesLine,
    string TelemetryLine,
    string Description,
    string AccentHex,
    double TargetLatitude,
    double TargetLongitude,
    bool CanShowTrail);