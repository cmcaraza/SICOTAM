
namespace SICOTAM.Models
{
    
    public sealed record GpsPosition(
        double Latitude,
        double Longitude,
        double? Altitude,
        double? SpeedMeterPerSecond,
        double? CourseDegrees,
        DateTime TimestampUtc);
}
