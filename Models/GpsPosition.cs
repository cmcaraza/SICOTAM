namespace SICOTAM.Models;

public sealed record GpsPosition(
    double Latitude,
    double Longitude,
    double? Altitude,
    double? Speed,
    double? Course,
    DateTime Timestamp)
{
    public double? AccuracyMeters { get; init; }
    public string? Provider { get; init; }
}