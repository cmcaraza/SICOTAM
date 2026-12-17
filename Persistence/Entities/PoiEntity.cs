using SQLite;

namespace SICOTAM.Persistence.Entities;

[Table("pois")]
public sealed class PoiEntity
{
    [PrimaryKey]
    [Column("id_tactico_hex")]
    public string IdTacticoHex { get; set; } = string.Empty;

    [Column("id_tactico")]
    public byte[] IdTactico { get; set; } = [];

    [Column("poi_name")]
    public string PoiName { get; set; } = string.Empty;

    [Column("poi_latitude")]
    public float PoiLatitude { get; set; }

    [Column("poi_longitude")]
    public float PoiLongitude { get; set; }

    [Column("poi_altitude")]
    public float PoiAltitude { get; set; }

    [Column("poi_source")]
    public byte[] PoiSource { get; set; } = [];

    [Column("poi_class")]
    public byte[] PoiClass { get; set; } = [];

    [Column("poi_description")]
    public string PoiDescription { get; set; } = string.Empty;

    [Column("sender_ip")]
    public string SenderIp { get; set; } = string.Empty;

    [Column("id_tactico_remisor")]
    public byte[]? IdTacticoRemisor { get; set; }

    [Column("updated_utc_ms")]
    public long UpdatedUtcMs { get; set; }
    
    [Column("is_manual")]
    public bool IsManual { get; set; }

    [Column("is_transmitted")]
    public bool IsTransmitted { get; set; }
}