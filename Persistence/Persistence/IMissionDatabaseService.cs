using Itzamna.Itdl;
using SICOTAM.Persistence.Entities;
using SICOTAM.Protocol;

namespace SICOTAM.Persistence;

public interface IMissionDatabaseService
{
    bool IsOpen { get; }
    string ActiveFolio { get; }

    Task<bool> OpenMissionAsync(string folio, byte[] missionKey);
    Task<bool> RotateMissionKeyAsync(string newFolio, byte[] newMissionKey);
    Task CloseAsync();
    Task PurgeActiveMissionAsync();

    // Chat (carga inicial 15, historial paginado en bloques de 30)
    Task SaveChatMessageAsync(TacticalChat chat, string senderName, bool isOutgoing);
    Task<IReadOnlyList<ChatMessageEntity>> GetRecentChatMessagesAsync(int limit = ItdlConstants.ChatInitialHistoryLimit);
    Task<int> GetChatMessageCountAsync();
    Task<IReadOnlyList<ChatMessageEntity>> GetOlderChatMessagesAsync(
        long beforeTimestampMs,
        string beforeIdMensajeHex,
        int limit = ItdlConstants.ChatHistoryPageSize);

    // Tracks (propio cada >= max(5 m, precisión*0.5), remotos cada >= 5 s, manuales al instante)
    Task<bool> SaveLocalPositionIfMovedAsync(
        byte[] localIdTactico,
        string localCallSign,
        double latitude,
        double longitude,
        double altitude,
        double? accuracyMeters = null,
        double? speedMps = null);

    Task<bool> SaveRemoteTrackIfDueAsync(TacticalTrack track, string senderIp);
    Task<bool> SaveManualTrackAsync(TacticalTrack track, string? localIpHost = null);
    Task<bool> UpsertEditableTrackAsync(TacticalTrack track, string? localIpHost = null);
    Task<IReadOnlyList<TrackHistoryEntity>> GetLatestTracksAsync();
    Task<IReadOnlyList<TrackHistoryEntity>> GetTrackTrailAsync(string idTacticoHex, int maxPoints = 0);
    Task<IReadOnlyList<TrackHistoryEntity>> GetOwnRouteTrailAsync(int maxPoints = 0);

    // POIs y AOIs (UPSERT por id_tactico)
    Task UpsertPoiAsync(PointOfInterest poi, string senderIp, bool isManual = false, bool isTransmitted = false);
    Task<IReadOnlyList<PoiEntity>> GetAllPoisAsync();

    Task UpsertAoiAsync(AreaOfInterest aoi, string senderIp, bool isManual = false, bool isTransmitted = false);
    Task<IReadOnlyList<AoiEntity>> GetAllAoisAsync();

    // Consulta individual para reconstrucción TX y actualización de estado transmitido
    Task<TrackHistoryEntity?> GetLatestTrackByIdAsync(string idTacticoHex);
    Task<PoiEntity?> GetPoiByIdAsync(string idTacticoHex);
    Task<AoiEntity?> GetAoiByIdAsync(string idTacticoHex);

    Task MarkTrackTransmittedAsync(string idTacticoHex);
    Task MarkPoiTransmittedAsync(string idTacticoHex);
    Task MarkAoiTransmittedAsync(string idTacticoHex);
}