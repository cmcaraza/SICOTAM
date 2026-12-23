namespace SICOTAM.Models;

public sealed record OfflineMapInfo(
    string FileName,
    string FilePath,
    string DisplayName,
    string Format,
    int MinZoom,
    int MaxZoom,
    long SizeBytes,
    double? MinLon,
    double? MinLat,
    double? MaxLon,
    double? MaxLat)
{
    public bool HasBounds =>
        MinLon.HasValue && MinLat.HasValue && MaxLon.HasValue && MaxLat.HasValue;

    public double CenterLon => HasBounds ? (MinLon!.Value + MaxLon!.Value) / 2.0 : -102.5528;
    public double CenterLat => HasBounds ? (MinLat!.Value + MaxLat!.Value) / 2.0 : 23.6345;

    public string SizeLabel => SizeBytes >= 1024L * 1024L
        ? $"{SizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{SizeBytes / 1024.0:F0} KB";

    public string SummaryLine => $"Zoom {MinZoom}–{MaxZoom} · {Format.ToUpperInvariant()} · {SizeLabel}";
}