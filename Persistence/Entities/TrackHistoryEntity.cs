using SQLite;

namespace SICOTAM.Persistence.Entities;

[Table("tracks_history")]
public sealed class TrackHistoryEntity
{
    [PrimaryKey, AutoIncrement]
    [Column("id")]
    public long Id { get; set; }

    [Indexed(Name = "IX_tracks_id_time", Order = 1)]
    [Column("id_tactico_hex")]
    public string IdTacticoHex { get; set; } = string.Empty;

    [Column("id_tactico")]
    public byte[] IdTactico { get; set; } = [];

    [Column("mmsi")]
    public int Mmsi { get; set; }

    [Column("tgt_rep_desc")]
    public byte[] TgtRepDesc { get; set; } = [];

    [Column("cat_euro_ctl")]
    public int CatEuroCtl { get; set; }

    [Column("class_track")]
    public byte[] ClassTrack { get; set; } = [];

    [Column("identity_track")]
    public byte[] IdentityTrack { get; set; } = [];

    [Column("dim_bat_track")]
    public byte[] DimBatTrack { get; set; } = [];

    [Column("mod_1_track")]
    public int Mod1Track { get; set; }

    [Column("mod_2_track")]
    public int Mod2Track { get; set; }

    [Column("mod_3_track")]
    public int Mod3Track { get; set; }

    [Column("lat_track")]
    public float LatTrack { get; set; }

    [Column("lon_track")]
    public float LonTrack { get; set; }

    [Column("altitud_track")]
    public float AltitudTrack { get; set; }

    [Column("curso_track")]
    public float CursoTrack { get; set; }

    [Column("vel_track")]
    public float VelTrack { get; set; }

    [Column("call_sign_track")]
    public string CallSignTrack { get; set; } = string.Empty;

    [Column("desc_track")]
    public string DescTrack { get; set; } = string.Empty;

    [Column("sender_ip")]
    public string SenderIp { get; set; } = string.Empty;

    // Reservado para la pasarela táctica de dominio cruzado
    [Column("id_tactico_remisor")]
    public byte[]? IdTacticoRemisor { get; set; }

    [Indexed]
    [Column("is_local")]
    public bool IsLocal { get; set; }

    [Indexed(Name = "IX_tracks_id_time", Order = 2)]
    [Column("received_utc_ms")]
    public long ReceivedUtcMs { get; set; }

    [Column("is_manual")]
    public bool IsManual { get; set; }

    [Column("is_transmitted")]
    public bool IsTransmitted { get; set; }
}