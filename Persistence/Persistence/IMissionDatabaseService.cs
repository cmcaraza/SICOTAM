using Itzamna.Itdl;
using SICOTAM.Persistence.Entities;

namespace SICOTAM.Persistence;

public interface IMissionDatabaseService
{
    bool IsOpen { get; }
    string ActiveFolio { get; }

    Task<bool> OpenMissionAsync(string folio, byte[] missionKey);
    Task<bool> RotateMissionKeyAsync(string newFolio, byte[] newMissionKey);
    Task CloseAsync();
    Task PurgeActiveMissionAsync();

    // Chat (últimos 15 mensajes al reanudar)
    Task SaveChatMessageAsync(TacticalChat chat, string senderName, bool isOutgoing);
    Task<IReadOnlyList<ChatMessageEntity>> GetRecentChatMessagesAsync(int limit = 15);

    // Tracks (propio cada al menos 10 m, remotos cada al menos 5 s)
    Task<bool> SaveLocalPositionIfMovedAsync(
        byte[] localIdTactico,
        string localCallSign,
        double latitude,
        double longitude,
        double altitude);

    Task<bool> SaveRemoteTrackIfDueAsync(TacticalTrack track, string senderIp);
    Task<IReadOnlyList<TrackHistoryEntity>> GetLatestTracksAsync();
    Task<IReadOnlyList<TrackHistoryEntity>> GetTrackTrailAsync(string idTacticoHex, int maxPoints = 150);

    // POIs y AOIs (UPSERT por id_tactico)
    Task UpsertPoiAsync(PointOfInterest poi, string senderIp);
    Task<IReadOnlyList<PoiEntity>> GetAllPoisAsync();

    Task UpsertAoiAsync(AreaOfInterest aoi, string senderIp);
    Task<IReadOnlyList<AoiEntity>> GetAllAoisAsync();
}