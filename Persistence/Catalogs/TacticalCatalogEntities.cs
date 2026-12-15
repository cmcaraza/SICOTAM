using SQLite;

namespace SICOTAM.Persistence.Catalogs;

[Table("catalog_items")]
public sealed class TacticalCatalogItemEntity
{
    [PrimaryKey]
    [Column("composite_key")]
    public string CompositeKey { get; set; } = string.Empty;

    [Indexed]
    [Column("catalog_type")]
    public string CatalogType { get; set; } = string.Empty;

    [Column("source_id")]
    public int SourceId { get; set; }

    [Column("descripcion")]
    public string Descripcion { get; set; } = string.Empty;

    [Indexed]
    [Column("hash_hex")]
    public string HashHex { get; set; } = string.Empty;

    [Column("hash_bytes")]
    public byte[] HashBytes { get; set; } = [];

    [Column("is_custom")]
    public bool IsCustom { get; set; }
}

[Table("category_dim_track")]
public sealed class CategoryDimTrackEntity
{
    [PrimaryKey]
    [Column("id_cat_dim")]
    public int IdCatDim { get; set; }

    [Indexed]
    [Column("id_category")]
    public int IdCategory { get; set; }

    [Indexed]
    [Column("id_dim_bat")]
    public int IdDimBat { get; set; }
}

[Table("cat_track_union_identity")]
public sealed class CatTrackUnionIdentityEntity
{
    [PrimaryKey]
    [Column("id_cat_tk_u_identity")]
    public int IdCatTkUIdentity { get; set; }

    [Indexed]
    [Column("id_category_tk")]
    public int IdCategoryTk { get; set; }

    [Indexed]
    [Column("id_identidad_tk")]
    public int IdIdentidadTk { get; set; }
}

public sealed record TacticalCatalogItem(
    TacticalCatalogType CatalogType,
    int SourceId,
    string Descripcion,
    string HashHex,
    byte[] HashBytes,
    bool IsCustom);

public sealed record ResolvedTrackCatalogs(
    TacticalCatalogItem DimBat,
    TacticalCatalogItem Identity,
    TacticalCatalogItem TrackClass);