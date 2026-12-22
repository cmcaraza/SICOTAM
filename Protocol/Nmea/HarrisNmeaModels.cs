namespace SICOTAM.Protocol.Nmea;

public sealed record HarrisNmeaFix(
    string NameCpa,
    string SentenceType,
    double Latitude,
    double Longitude,
    double? AltitudeMeters,
    double? SpeedKnots,
    double? CourseDegrees,
    DateTime UtcTimestamp,
    string SenderIp,
    string RawSentence);

public sealed record HarrisNmeaParseResult(
    bool Success,
    HarrisNmeaFix? Fix,
    string ErrorReason);