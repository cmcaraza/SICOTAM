using SQLite;

namespace SICOTAM.Persistence.Entities;

[Table("aois")]
public sealed class AoiEntity
{
    [PrimaryKey]
    [Column("id_tactico_hex")]
    public string IdTacticoHex { get; set; } = string.Empty;

    [Column("id_tactico")]
    public byte[] IdTactico { get; set; } = [];

    [Column("aoi_points")]
    public int AoiPoints { get; set; }

    [Column("aoi_min_alt")]
    public float AoiMinAlt { get; set; }

    [Column("aoi_max_alt")]
    public float AoiMaxAlt { get; set; }

    [Column("aoi_coord_poligon")]
    public byte[] AoiCoordPoligon { get; set; } = [];

    [Column("radius")]
    public float Radius { get; set; }

    [Column("aoi_source")]
    public byte[] AoiSource { get; set; } = [];

    [Column("aoi_class")]
    public byte[] AoiClass { get; set; } = [];

    [Column("aoi_description")]
    public string AoiDescription { get; set; } = string.Empty;

    [Column("aoi_area_type")]
    public byte[] AoiAreaType { get; set; } = [];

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