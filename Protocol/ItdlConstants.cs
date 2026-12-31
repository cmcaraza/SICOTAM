
namespace SICOTAM.Protocol
{
    /// <summary>
    /// Fuente única de verdad de constantes operativas, criptográficas, de red, GNSS, BFT
    /// y visualización para SIMEDT v2.0.0 (sincronizada con docs/PARAMETROS_OPERATIVOS_ITDL.md).
    /// </summary>
    public static class ItdlConstants
    {
        // ==================== 1. MARCO BINARIO Y CRIPTOGRAFÍA ====================
        public static ReadOnlySpan<byte> HeaderSync => "JRC"u8;
        public static ReadOnlySpan<byte> FooterSync => "PZT"u8;

        public const int HeaderSize = 3;
        public const int TypeSize = 1;
        public const int LengthSize = 4;
        public const int AadHeaderSize = HeaderSize + TypeSize + LengthSize; // 8 bytes (JRC + TPO_MSJE + LEN)
        public const int IvSize = 12;
        public const int TagSize = 16;
        public const int FooterSize = 3;
        public const int KeySizeBytes = 32;

        public const int MinFrameSize =
            AadHeaderSize + IvSize + TagSize + FooterSize; // 39 bytes

        public const int Pbkdf2Iterations = 200_000;
        public const int IvDeduplicationCacheTtlSeconds = 10;

        // ==================== 2. RED, PUERTOS Y PRESENCIA ====================
        public const string DefaultMulticastAddress = "239.168.20.2";
        public const int DefaultRfPort = 5005;
        public const int DefaultWanPort = 5006;
        public const int DefaultHarrisNmeaPort = 10011;

        public const int MinUdpPort = 1024;
        public const int MaxUdpPort = 65535;

        public const int DefaultMulticastTtl = 32;
        public const int MinMulticastTtl = 1;
        public const int MaxMulticastTtl = 255;

        public const int DefaultHeartbeatIntervalMs = 1000;
        public const int MinHeartbeatIntervalMs = 250;
        public const int MaxHeartbeatIntervalMs = 60_000;

        public const int DefaultPresenceTimeoutSeconds = 40;
        public const int MinPresenceTimeoutSeconds = 5;
        public const int MaxPresenceTimeoutSeconds = 300;
        public const int MinPresenceTimeoutHeartbeatMultiplier = 3;
        public const int PresenceSweepIntervalSeconds = 1;

        public const int WanCotLossAlertSeconds = 20;

        // ==================== 3. GNSS, FILTRADO, FLECHA Y BFT ====================
        public const long GpsHardwareMinTimeMs = 1000;
        public const float GpsHardwareMinDistanceMeters = 0f;
        public const long NetworkFallbackMinTimeMs = 2000;
        public const int GpsPriorityWindowSeconds = 10;
        public const double MaxGpsFixAgeSeconds = 15.0;

        public const double MaxGnssAccuracyMeters = 20.0;
        public const double MaxNetworkAccuracyMeters = 20.0;

        public const double LocalRouteMinStepMeters = 5.0;
        public const double LocalRouteAccuracyStepFactor = 0.5;

        public const double OwnArrowDeadzoneSpeedMps = 0.8;
        public const double OwnArrowDeadzoneMinDistanceMeters = 3.0;
        public const double OwnArrowDeadzoneAccuracyFactor = 0.5;
        public const double OwnHeadingFreezeSpeedMps = 1.5;

        public const double AntiBounceMaxSpeedMps = 110.0;
        public const double AntiBounceMinConfirmRadiusMeters = 35.0;
        public const double AntiBounceContinuityFactor = 1.5;

        public const int BftMovingTxIntervalSeconds = 5;
        public const double BftMovingMinDistanceMeters = 5.0;
        public const int BftStationaryTxIntervalSeconds = 30;
        public const int BftSignalLossAlertSeconds = 20;
        public const int BftSummaryLogIntervalSeconds = 60;

        public const int HarrisAltitudeCacheTtlSeconds = 15;
        public const int HarrisRejectLogThrottleSeconds = 15;

        // ==================== 4. PERSISTENCIA, CHAT Y OBJETOS TÁCTICOS ====================
        public const int RemoteTrackMinSaveIntervalSeconds = 5;
        public const double TrailSimplificationToleranceMeters = 3.0;

        public const int ChatInitialHistoryLimit = 15;
        public const int ChatHistoryPageSize = 30;

        public const int MaxPoiNameLength = 50;
        public const int MaxTrackCallSignLength = 150;
        public const int MaxTacticalDescriptionLength = 250;
        public const string QuickPoiDefaultClass = "PRIORIDAD 1";

        public const int AoiCircleSegments = 48;
        public const double AoiDefaultCircleRadiusMeters = 500.0;

        // Factor vigente (km -> metros) pendiente de validación cruzada en compuerta RF contra ITZAMNÁ
        public const double AoiRadiusToMetersMultiplier = 1000.0;
    }
}
