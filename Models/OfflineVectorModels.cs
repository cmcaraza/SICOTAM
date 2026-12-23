namespace SICOTAM.Models;

public sealed record OfflineVectorLayerInfo(
    string FileName,
    string FilePath,
    string TableName,
    string DisplayName,
    string SourceFormat,
    string GeometryType,
    int SrsId,
    int FeatureCount,
    long FileSizeBytes,
    string AccentHex,
    double? MinLon,
    double? MinLat,
    double? MaxLon,
    double? MaxLat)
{
    public string LayerKey => $"{FileName}::{TableName}";

    public bool HasBounds =>
        MinLon.HasValue && MinLat.HasValue && MaxLon.HasValue && MaxLat.HasValue;

    public double CenterLon => HasBounds ? (MinLon!.Value + MaxLon!.Value) / 2.0 : -102.5528;
    public double CenterLat => HasBounds ? (MinLat!.Value + MaxLat!.Value) / 2.0 : 23.6345;

    public string SizeLabel => FileSizeBytes >= 1024L * 1024L
        ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, FileSizeBytes / 1024.0):F0} KB";

    public string SummaryLine =>
        $"{SourceFormat} · {GeometryType} · {FeatureCount} elem. · {SizeLabel}";
}