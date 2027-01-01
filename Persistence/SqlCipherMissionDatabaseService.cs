using System.Collections.Concurrent;
using System.Text;
using Itzamna.Itdl;
using SICOTAM.Persistence.Entities;
using SICOTAM.Protocol;
using SICOTAM.Services;
using SQLite;

namespace SICOTAM.Persistence;

public sealed class SqlCipherMissionDatabaseService : IMissionDatabaseService
{
    private const double LocalMinDistanceMeters = ItdlConstants.LocalRouteMinStepMeters;
    private static readonly TimeSpan RemoteTrackMinSaveInterval =
        TimeSpan.FromSeconds(ItdlConstants.RemoteTrackMinSaveIntervalSeconds);

    private readonly ITacticalLogService _logService;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly ConcurrentDictionary<string, DateTime> _lastRemoteTrackSavedUtc =
        new(StringComparer.OrdinalIgnoreCase);

    private SQLiteAsyncConnection? _connection;
    private string _activeFolio = string.Empty;
    private string _activeDbPath = string.Empty;
    private (double Lat, double Lon, DateTime Utc)? _lastLocalSavedPoint;
    private (double Lat, double Lon, DateTime Utc)? _pendingLocalJump;

    public bool IsOpen => _connection is not null;
    public string ActiveFolio => _activeFolio;

    public SqlCipherMissionDatabaseService(ITacticalLogService logService)
    {
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
    }

    public async Task<bool> OpenMissionAsync(string folio, byte[] missionKey)
    {
        if (string.IsNullOrWhiteSpace(folio) || missionKey is not { Length: ItdlConstants.KeySizeBytes })
        {
            _logService.Log("DB-ERR", "No se pudo abrir BD: Folio o llave de misión inválida.");
            return false;
        }

        await _dbLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await OpenInternalAsync(folio, missionKey).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<bool> RotateMissionKeyAsync(string newFolio, byte[] newMissionKey)
    {
        if (string.IsNullOrWhiteSpace(newFolio) || newMissionKey is not { Length: ItdlConstants.KeySizeBytes })
            return false;

        await _dbLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string normalizedNewFolio = SanitizeFolio(newFolio);

            if (_connection is not null &&
                string.Equals(_activeFolio, normalizedNewFolio, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string newKeyHex = Convert.ToHexString(newMissionKey);
                    await _connection.ExecuteScalarAsync<string>("PRAGMA wal_checkpoint(TRUNCATE);").ConfigureAwait(false);
                    await _connection.ExecuteScalarAsync<string>($"PRAGMA rekey = '{newKeyHex}';").ConfigureAwait(false);
                    _logService.Log("DB", $"SQLCipher REKEY completado (Folio: {_activeFolio})");
                    return true;
                }
                catch (Exception ex)
                {
                    _logService.Log("DB-ERR", $"Fallo en REKEY SQLCipher: {ex.Message}");
                    return false;
                }
            }

            bool opened = await OpenInternalAsync(newFolio, newMissionKey).ConfigureAwait(false);
            if (opened)
            {
                _logService.Log("DB", $"Cambio de BD cifrada al nuevo Folio: {_activeFolio}");
            }

            return opened;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task CloseAsync()
    {
        await _dbLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task PurgeActiveMissionAsync()
    {
        await _dbLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string pathToDelete = _activeDbPath;
            string purgedFolio = _activeFolio;

            await CloseInternalAsync().ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(pathToDelete))
            {
                DeleteFileSafe(pathToDelete);
                DeleteFileSafe(pathToDelete + "-wal");
                DeleteFileSafe(pathToDelete + "-shm");
                DeleteFileSafe(pathToDelete + "-journal");
                _logService.Log("DB", $"PURGA completada: BD cifrada eliminada (Folio: {purgedFolio})");
            }
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveChatMessageAsync(TacticalChat chat, string senderName, bool isOutgoing)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || chat is null)
            return;

        byte[] idMensajeBytes = chat.IdMensaje.Length > 0
            ? chat.IdMensaje.ToByteArray()
            : Guid.NewGuid().ToByteArray(bigEndian: true);

        var entity = new ChatMessageEntity
        {
            IdMensajeHex = Convert.ToHexString(idMensajeBytes),
            IdMensaje = idMensajeBytes,
            IdTactico = chat.IdTactico.ToByteArray(),
            TimestampMs = chat.Timestamp > 0 ? chat.Timestamp : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Mensaje = chat.Mensaje ?? string.Empty,
            SenderName = string.IsNullOrWhiteSpace(senderName) ? "DESCONOCIDO" : senderName.Trim(),
            IsOutgoing = isOutgoing
        };

        try
        {
            await conn.InsertOrReplaceAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando chat: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<ChatMessageEntity>> GetRecentChatMessagesAsync(
        int limit = ItdlConstants.ChatInitialHistoryLimit)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || limit <= 0)
            return Array.Empty<ChatMessageEntity>();

        try
        {
            List<ChatMessageEntity> newestFirst = await conn.QueryAsync<ChatMessageEntity>(
                "SELECT * FROM chat_messages ORDER BY timestamp_ms DESC, id_mensaje_hex DESC LIMIT ?;",
                limit).ConfigureAwait(false);

            newestFirst.Reverse();
            return newestFirst;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error leyendo historial de chat: {ex.Message}");
            return Array.Empty<ChatMessageEntity>();
        }
    }

    public async Task<int> GetChatMessageCountAsync()
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null)
            return 0;

        try
        {
            return await conn.Table<ChatMessageEntity>().CountAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error contando mensajes de chat: {ex.Message}");
            return 0;
        }
    }

    public async Task<IReadOnlyList<ChatMessageEntity>> GetOlderChatMessagesAsync(
        long beforeTimestampMs,
        string beforeIdMensajeHex,
        int limit = ItdlConstants.ChatHistoryPageSize)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || limit <= 0)
            return Array.Empty<ChatMessageEntity>();

        string safeIdHex = beforeIdMensajeHex ?? string.Empty;

        try
        {
            const string sql = """
                SELECT *
                FROM chat_messages
                WHERE timestamp_ms < ? OR (timestamp_ms = ? AND id_mensaje_hex < ?)
                ORDER BY timestamp_ms DESC, id_mensaje_hex DESC
                LIMIT ?;
                """;

            List<ChatMessageEntity> olderNewestFirst = await conn.QueryAsync<ChatMessageEntity>(
                sql,
                beforeTimestampMs,
                beforeTimestampMs,
                safeIdHex,
                limit).ConfigureAwait(false);

            olderNewestFirst.Reverse();
            return olderNewestFirst;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error cargando historial antiguo de chat: {ex.Message}");
            return Array.Empty<ChatMessageEntity>();
        }
    }

    public async Task<bool> SaveLocalPositionIfMovedAsync(
        byte[] localIdTactico,
        string localCallSign,
        double latitude,
        double longitude,
        double altitude,
        double? accuracyMeters = null,
        double? speedMps = null)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || localIdTactico is not { Length: > 0 })
            return false;

        // Umbral GNSS unificado v2.0.0 (pantalla y BD): <= 20 m
        if (accuracyMeters.HasValue && accuracyMeters.Value > ItdlConstants.MaxGnssAccuracyMeters)
            return false;

        DateTime nowUtc = DateTime.UtcNow;

        if (_lastLocalSavedPoint is { } prev)
        {
            double distMeters = CalculateHaversineMeters(prev.Lat, prev.Lon, latitude, longitude);

            // Paso mínimo dinámico: max(5 m, precisión * 0.5)
            double dynamicMinStep = accuracyMeters.HasValue
                ? Math.Max(LocalMinDistanceMeters, accuracyMeters.Value * ItdlConstants.LocalRouteAccuracyStepFactor)
                : LocalMinDistanceMeters;

            if (distMeters < dynamicMinStep)
            {
                _pendingLocalJump = null;
                return false;
            }

            double elapsedSec = Math.Max(0.5, (nowUtc - prev.Utc).TotalSeconds);
            double impliedSpeedMps = distMeters / elapsedSec;

            // Filtro anti-rebote v2.0.0 (helicóptero + tierra, agnóstico al rol): techo 110 m/s (~396 km/h)
            if (distMeters > ItdlConstants.AntiBounceMinConfirmRadiusMeters &&
                impliedSpeedMps > ItdlConstants.AntiBounceMaxSpeedMps)
            {
                if (_pendingLocalJump is { } pending)
                {
                    double confirmDt = Math.Max(0.5, (nowUtc - pending.Utc).TotalSeconds);
                    double refSpeed = Math.Clamp(speedMps ?? 0.0, 0.0, ItdlConstants.AntiBounceMaxSpeedMps);
                    double confirmRadius = Math.Max(
                        ItdlConstants.AntiBounceMinConfirmRadiusMeters,
                        refSpeed * confirmDt * ItdlConstants.AntiBounceContinuityFactor);

                    if (CalculateHaversineMeters(pending.Lat, pending.Lon, latitude, longitude) <= confirmRadius)
                    {
                        _pendingLocalJump = null;
                    }
                    else
                    {
                        _pendingLocalJump = (latitude, longitude, nowUtc);
                        return false;
                    }
                }
                else
                {
                    _pendingLocalJump = (latitude, longitude, nowUtc);
                    return false;
                }
            }
            else
            {
                _pendingLocalJump = null;
            }
        }

        _lastLocalSavedPoint = (latitude, longitude, nowUtc);

        var entity = new TrackHistoryEntity
        {
            IdTacticoHex = Convert.ToHexString(localIdTactico),
            IdTactico = localIdTactico,
            LatTrack = (float)latitude,
            LonTrack = (float)longitude,
            AltitudTrack = (float)altitude,
            CallSignTrack = string.IsNullOrWhiteSpace(localCallSign) ? "LOCAL" : localCallSign.Trim(),
            SenderIp = "LOCAL",
            IsLocal = true,
            ReceivedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        try
        {
            await conn.InsertAsync(entity).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando posición local: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SaveRemoteTrackIfDueAsync(TacticalTrack track, string senderIp)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || track is null || track.IdTactico.IsEmpty)
            return false;

        byte[] idBytes = track.IdTactico.ToByteArray();
        string idHex = Convert.ToHexString(idBytes);
        DateTime now = DateTime.UtcNow;

        if (_lastRemoteTrackSavedUtc.TryGetValue(idHex, out DateTime lastSaved) &&
            (now - lastSaved) < RemoteTrackMinSaveInterval)
        {
            return false;
        }

        _lastRemoteTrackSavedUtc[idHex] = now;

        var entity = new TrackHistoryEntity
        {
            IdTacticoHex = idHex,
            IdTactico = idBytes,
            Mmsi = track.Mmsi,
            TgtRepDesc = track.TgtRepDesc.ToByteArray(),
            CatEuroCtl = track.CatEuroCtl,
            ClassTrack = track.ClassTrack.ToByteArray(),
            IdentityTrack = track.IdentityTrack.ToByteArray(),
            DimBatTrack = track.DimBatTrack.ToByteArray(),
            Mod1Track = track.Mod1Track,
            Mod2Track = track.Mod2Track,
            Mod3Track = track.Mod3Track,
            LatTrack = track.LatTrack,
            LonTrack = track.LonTrack,
            AltitudTrack = track.AltitudTrack,
            CursoTrack = track.CursoTrack,
            VelTrack = track.VelTrack,
            CallSignTrack = track.CallSignTrack ?? string.Empty,
            DescTrack = track.DescTrack ?? string.Empty,
            SenderIp = senderIp ?? string.Empty,
            IdTacticoRemisor = track.IdTacticoRemitente.IsEmpty ? null : track.IdTacticoRemitente.ToByteArray(),
            IsLocal = false,
            ReceivedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        try
        {
            await conn.InsertAsync(entity).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando track remoto: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SaveManualTrackAsync(TacticalTrack track, string? localIpHost = null)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || track is null || track.IdTactico.IsEmpty)
            return false;

        byte[] idBytes = track.IdTactico.ToByteArray();

        var entity = new TrackHistoryEntity
        {
            IdTacticoHex = Convert.ToHexString(idBytes),
            IdTactico = idBytes,
            Mmsi = track.Mmsi,
            TgtRepDesc = track.TgtRepDesc.ToByteArray(),
            CatEuroCtl = track.CatEuroCtl,
            ClassTrack = track.ClassTrack.ToByteArray(),
            IdentityTrack = track.IdentityTrack.ToByteArray(),
            DimBatTrack = track.DimBatTrack.ToByteArray(),
            Mod1Track = track.Mod1Track,
            Mod2Track = track.Mod2Track,
            Mod3Track = track.Mod3Track,
            LatTrack = track.LatTrack,
            LonTrack = track.LonTrack,
            AltitudTrack = track.AltitudTrack,
            CursoTrack = track.CursoTrack,
            VelTrack = track.VelTrack,
            CallSignTrack = track.CallSignTrack ?? string.Empty,
            DescTrack = track.DescTrack ?? string.Empty,
            SenderIp = localIpHost ?? string.Empty,
            IdTacticoRemisor = track.IdTacticoRemitente.IsEmpty ? null : track.IdTacticoRemitente.ToByteArray(),
            IsLocal = false,
            IsManual = true,
            IsTransmitted = false,
            ReceivedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        try
        {
            await conn.InsertAsync(entity).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando track manual: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> UpsertEditableTrackAsync(TacticalTrack track, string? localIpHost = null)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || track is null || track.IdTactico.IsEmpty)
            return false;

        byte[] idBytes = track.IdTactico.ToByteArray();
        string idHex = Convert.ToHexString(idBytes);
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        try
        {
            TrackHistoryEntity? latest = await conn.Table<TrackHistoryEntity>()
                .Where(t => t.IdTacticoHex == idHex)
                .OrderByDescending(t => t.Id)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            // Candado defensivo en BD: nunca sobrescribir registros de posición propia (IsLocal)
            if (latest is { IsLocal: true })
            {
                _logService.Log("DB-WARN", "Edición bloqueada en BD: el id_tactico corresponde a posición propia.");
                return false;
            }

            if (latest is not null)
            {
                latest.IdTactico = idBytes;
                latest.Mmsi = track.Mmsi;
                latest.TgtRepDesc = track.TgtRepDesc.ToByteArray();
                latest.CatEuroCtl = track.CatEuroCtl;
                latest.ClassTrack = track.ClassTrack.ToByteArray();
                latest.IdentityTrack = track.IdentityTrack.ToByteArray();
                latest.DimBatTrack = track.DimBatTrack.ToByteArray();
                latest.Mod1Track = track.Mod1Track;
                latest.Mod2Track = track.Mod2Track;
                latest.Mod3Track = track.Mod3Track;
                latest.LatTrack = track.LatTrack;
                latest.LonTrack = track.LonTrack;
                latest.AltitudTrack = track.AltitudTrack;
                latest.CursoTrack = track.CursoTrack;
                latest.VelTrack = track.VelTrack;
                latest.CallSignTrack = track.CallSignTrack ?? string.Empty;
                latest.DescTrack = track.DescTrack ?? string.Empty;
                latest.SenderIp = localIpHost ?? string.Empty;
                latest.IdTacticoRemisor = track.IdTacticoRemitente.IsEmpty ? null : track.IdTacticoRemitente.ToByteArray();
                latest.IsLocal = false;
                latest.IsManual = true;
                latest.IsTransmitted = false;
                latest.ReceivedUtcMs = nowUtcMs;

                await conn.UpdateAsync(latest).ConfigureAwait(false);
                return true;
            }

            var entity = new TrackHistoryEntity
            {
                IdTacticoHex = idHex,
                IdTactico = idBytes,
                Mmsi = track.Mmsi,
                TgtRepDesc = track.TgtRepDesc.ToByteArray(),
                CatEuroCtl = track.CatEuroCtl,
                ClassTrack = track.ClassTrack.ToByteArray(),
                IdentityTrack = track.IdentityTrack.ToByteArray(),
                DimBatTrack = track.DimBatTrack.ToByteArray(),
                Mod1Track = track.Mod1Track,
                Mod2Track = track.Mod2Track,
                Mod3Track = track.Mod3Track,
                LatTrack = track.LatTrack,
                LonTrack = track.LonTrack,
                AltitudTrack = track.AltitudTrack,
                CursoTrack = track.CursoTrack,
                VelTrack = track.VelTrack,
                CallSignTrack = track.CallSignTrack ?? string.Empty,
                DescTrack = track.DescTrack ?? string.Empty,
                SenderIp = localIpHost ?? string.Empty,
                IdTacticoRemisor = track.IdTacticoRemitente.IsEmpty ? null : track.IdTacticoRemitente.ToByteArray(),
                IsLocal = false,
                IsManual = true,
                IsTransmitted = false,
                ReceivedUtcMs = nowUtcMs
            };

            await conn.InsertAsync(entity).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error actualizando track editable: {ex.Message}");
            return false;
        }
    }

    public async Task<IReadOnlyList<TrackHistoryEntity>> GetLatestTracksAsync()
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null)
            return Array.Empty<TrackHistoryEntity>();

        try
        {
            const string sql = """
                SELECT t.*
                FROM tracks_history t
                INNER JOIN (
                    SELECT id_tactico_hex, MAX(id) AS max_id
                    FROM tracks_history
                    GROUP BY id_tactico_hex
                ) latest ON t.id = latest.max_id
                """;

            return await conn.QueryAsync<TrackHistoryEntity>(sql).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error cargando últimos tracks: {ex.Message}");
            return Array.Empty<TrackHistoryEntity>();
        }
    }

    public async Task<IReadOnlyList<TrackHistoryEntity>> GetTrackTrailAsync(string idTacticoHex, int maxPoints = 0)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return Array.Empty<TrackHistoryEntity>();

        try
        {
            if (maxPoints <= 0)
            {
                return await conn.Table<TrackHistoryEntity>()
                    .Where(t => t.IdTacticoHex == idTacticoHex)
                    .OrderBy(t => t.Id)
                    .ToListAsync()
                    .ConfigureAwait(false);
            }

            List<TrackHistoryEntity> points = await conn.Table<TrackHistoryEntity>()
                .Where(t => t.IdTacticoHex == idTacticoHex)
                .OrderByDescending(t => t.Id)
                .Take(maxPoints)
                .ToListAsync()
                .ConfigureAwait(false);

            points.Reverse();
            return points;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error cargando estela de track: {ex.Message}");
            return Array.Empty<TrackHistoryEntity>();
        }
    }

    public async Task<IReadOnlyList<TrackHistoryEntity>> GetOwnRouteTrailAsync(int maxPoints = 0)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null)
            return Array.Empty<TrackHistoryEntity>();

        try
        {
            if (maxPoints <= 0)
            {
                return await conn.Table<TrackHistoryEntity>()
                    .Where(t => t.IsLocal)
                    .OrderBy(t => t.Id)
                    .ToListAsync()
                    .ConfigureAwait(false);
            }

            List<TrackHistoryEntity> points = await conn.Table<TrackHistoryEntity>()
                .Where(t => t.IsLocal)
                .OrderByDescending(t => t.Id)
                .Take(maxPoints)
                .ToListAsync()
                .ConfigureAwait(false);

            points.Reverse();
            return points;
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error cargando ruta propia: {ex.Message}");
            return Array.Empty<TrackHistoryEntity>();
        }
    }

    public async Task UpsertPoiAsync(
        PointOfInterest poi,
        string senderIp,
        bool isManual = false,
        bool isTransmitted = false)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || poi is null || poi.IdTactico.IsEmpty)
            return;

        byte[] idBytes = poi.IdTactico.ToByteArray();

        var entity = new PoiEntity
        {
            IdTacticoHex = Convert.ToHexString(idBytes),
            IdTactico = idBytes,
            PoiName = poi.PoiName ?? string.Empty,
            PoiLatitude = poi.PoiLatitude,
            PoiLongitude = poi.PoiLongitude,
            PoiAltitude = poi.PoiAltitude,
            PoiSource = poi.PoiSource.ToByteArray(),
            PoiClass = poi.PoiClass.ToByteArray(),
            PoiDescription = poi.PoiDescription ?? string.Empty,
            SenderIp = senderIp ?? string.Empty,
            IdTacticoRemisor = poi.IdTacticoRemitente.IsEmpty ? null : poi.IdTacticoRemitente.ToByteArray(),
            IsManual = isManual,
            IsTransmitted = isTransmitted,
            UpdatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        try
        {
            await conn.InsertOrReplaceAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando POI: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<PoiEntity>> GetAllPoisAsync()
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null)
            return Array.Empty<PoiEntity>();

        try
        {
            return await conn.Table<PoiEntity>().ToListAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error leyendo POIs: {ex.Message}");
            return Array.Empty<PoiEntity>();
        }
    }

    public async Task UpsertAoiAsync(
        AreaOfInterest aoi,
        string senderIp,
        bool isManual = false,
        bool isTransmitted = false)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || aoi is null || aoi.IdTactico.IsEmpty)
            return;

        byte[] idBytes = aoi.IdTactico.ToByteArray();

        var entity = new AoiEntity
        {
            IdTacticoHex = Convert.ToHexString(idBytes),
            IdTactico = idBytes,
            AoiPoints = aoi.AoiPoints,
            AoiMinAlt = aoi.AoiMinAlt,
            AoiMaxAlt = aoi.AoiMaxAlt,
            AoiCoordPoligon = aoi.AoiCoordPoligon.ToByteArray(),
            Radius = aoi.Radius,
            AoiSource = aoi.AoiSource.ToByteArray(),
            AoiClass = aoi.AoiClass.ToByteArray(),
            AoiDescription = aoi.AoiDescription ?? string.Empty,
            AoiAreaType = aoi.AoiAreaType.ToByteArray(),
            SenderIp = senderIp ?? string.Empty,
            IdTacticoRemisor = aoi.IdTacticoRemitente.IsEmpty ? null : aoi.IdTacticoRemitente.ToByteArray(),
            IsManual = isManual,
            IsTransmitted = isTransmitted,
            UpdatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        try
        {
            await conn.InsertOrReplaceAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error guardando AOI: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<AoiEntity>> GetAllAoisAsync()
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null)
            return Array.Empty<AoiEntity>();

        try
        {
            return await conn.Table<AoiEntity>().ToListAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error leyendo AOIs: {ex.Message}");
            return Array.Empty<AoiEntity>();
        }
    }

    public async Task<TrackHistoryEntity?> GetLatestTrackByIdAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return null;

        try
        {
            return await conn.Table<TrackHistoryEntity>()
                .Where(t => t.IdTacticoHex == idTacticoHex)
                .OrderByDescending(t => t.Id)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error consultando track por ID: {ex.Message}");
            return null;
        }
    }

    public async Task<PoiEntity?> GetPoiByIdAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return null;

        try
        {
            return await conn.FindAsync<PoiEntity>(idTacticoHex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error consultando POI por ID: {ex.Message}");
            return null;
        }
    }

    public async Task<AoiEntity?> GetAoiByIdAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return null;

        try
        {
            return await conn.FindAsync<AoiEntity>(idTacticoHex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error consultando AOI por ID: {ex.Message}");
            return null;
        }
    }

    public async Task MarkTrackTransmittedAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return;

        try
        {
            await conn.ExecuteAsync(
                "UPDATE tracks_history SET is_transmitted = 1 WHERE id_tactico_hex = ? AND is_local = 0;",
                idTacticoHex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error marcando track transmitido: {ex.Message}");
        }
    }

    public async Task MarkPoiTransmittedAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return;

        try
        {
            await conn.ExecuteAsync(
                "UPDATE pois SET is_transmitted = 1 WHERE id_tactico_hex = ?;",
                idTacticoHex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error marcando POI transmitido: {ex.Message}");
        }
    }

    public async Task MarkAoiTransmittedAsync(string idTacticoHex)
    {
        SQLiteAsyncConnection? conn = _connection;
        if (conn is null || string.IsNullOrWhiteSpace(idTacticoHex))
            return;

        try
        {
            await conn.ExecuteAsync(
                "UPDATE aois SET is_transmitted = 1 WHERE id_tactico_hex = ?;",
                idTacticoHex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logService.Log("DB-ERR", $"Error marcando AOI transmitida: {ex.Message}");
        }
    }

    private async Task<bool> OpenInternalAsync(string folio, byte[] missionKey)
    {
        await CloseInternalAsync().ConfigureAwait(false);

        string safeFolio = SanitizeFolio(folio);
        string missionsDir = Path.Combine(FileSystem.AppDataDirectory, "missions");
        Directory.CreateDirectory(missionsDir);

        string dbPath = Path.Combine(missionsDir, $"mission_{safeFolio}.db");
        string keyHex = Convert.ToHexString(missionKey);

        var options = new SQLiteConnectionString(
            dbPath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex,
            storeDateTimeAsTicks: true,
            key: keyHex);

        var conn = new SQLiteAsyncConnection(options);

        try
        {
            _ = await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM sqlite_master;").ConfigureAwait(false);
            _ = await conn.ExecuteScalarAsync<string>("PRAGMA journal_mode = WAL;").ConfigureAwait(false);
            _ = await conn.ExecuteScalarAsync<string>("PRAGMA synchronous = NORMAL;").ConfigureAwait(false);

            await conn.CreateTableAsync<TrackHistoryEntity>().ConfigureAwait(false);
            await conn.CreateTableAsync<PoiEntity>().ConfigureAwait(false);
            await conn.CreateTableAsync<AoiEntity>().ConfigureAwait(false);
            await conn.CreateTableAsync<ChatMessageEntity>().ConfigureAwait(false);

            _connection = conn;
            _activeFolio = safeFolio;
            _activeDbPath = dbPath;
            _lastLocalSavedPoint = null;
            _pendingLocalJump = null;
            _lastRemoteTrackSavedUtc.Clear();

            _logService.Log("DB", $"SQLCipher listo (Folio: {safeFolio})");
            return true;
        }
        catch (SQLiteException ex)
        {
            try { await conn.CloseAsync().ConfigureAwait(false); } catch { }
            _logService.Log("DB-ERR", $"Fallo abriendo BD cifrada (llave distinta o archivo dañado): {ex.Message}");
            return false;
        }
    }

    private async Task CloseInternalAsync()
    {
        if (_connection is not null)
        {
            try { await _connection.CloseAsync().ConfigureAwait(false); } catch { }
            _connection = null;
        }

        _activeFolio = string.Empty;
        _activeDbPath = string.Empty;
        _lastLocalSavedPoint = null;
        _pendingLocalJump = null;
        _lastRemoteTrackSavedUtc.Clear();
    }

    private static void DeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static string SanitizeFolio(string folio)
    {
        var sb = new StringBuilder(folio.Length);
        foreach (char c in folio.Trim().ToUpperInvariant())
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return sb.Length == 0 ? "SIN_FOLIO" : sb.ToString();
    }

    private static double CalculateHaversineMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthRadiusMeters = 6_371_000.0;
        double dLat = DegreesToRadians(lat2 - lat1);
        double dLon = DegreesToRadians(lon2 - lon1);
        double rLat1 = DegreesToRadians(lat1);
        double rLat2 = DegreesToRadians(lat2);

        double sinLat = Math.Sin(dLat / 2.0);
        double sinLon = Math.Sin(dLon / 2.0);
        double a = (sinLat * sinLat) + (Math.Cos(rLat1) * Math.Cos(rLat2) * sinLon * sinLon);
        double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
        return EarthRadiusMeters * c;
    }

    private static double DegreesToRadians(double deg) => deg * (Math.PI / 180.0);
}