using System.Text;

namespace SICOTAM.Persistence.Catalogs;

public enum TacticalCatalogType
{
    DimencionBatalla,
    ClassTrack,
    TrackIdentity,
    FuenteTrack,
    ClassPoi,
    ClassAoi,
    TypeAoi,
    FuentePoiAoi,
    NameRolEdt,
    FuentePvlo,
    RolSistema
}

public static class TacticalCatalogTypeExtensions
{
    public static bool UsesUtf8Encoding(this TacticalCatalogType catalogType) =>
        catalogType is TacticalCatalogType.NameRolEdt or TacticalCatalogType.RolSistema;

    public static Encoding GetHashEncoding(this TacticalCatalogType catalogType) =>
        catalogType.UsesUtf8Encoding() ? Encoding.UTF8 : Encoding.Latin1;

    public static string GetCharsetLabel(this TacticalCatalogType catalogType) =>
        catalogType.UsesUtf8Encoding() ? "UTF-8" : "LATIN1";

    public static string GetDisplayName(this TacticalCatalogType catalogType) => catalogType switch
    {
        TacticalCatalogType.ClassPoi => "Clasificación POI (class_POI)",
        TacticalCatalogType.ClassAoi => "Clasificación AOI (class_AOI)",
        TacticalCatalogType.TypeAoi => "Tipo de Geometría AOI (type_AOI)",
        TacticalCatalogType.ClassTrack => "Clasificación Traza (class_track)",
        TacticalCatalogType.TrackIdentity => "Identidad Traza (track_identity)",
        TacticalCatalogType.DimencionBatalla => "Dimensión de Batalla (DimencionBatalla)",
        TacticalCatalogType.FuenteTrack => "Fuente Traza (fuente)",
        TacticalCatalogType.FuentePoiAoi => "Fuente POI / AOI (fuentePOIAOI)",
        TacticalCatalogType.NameRolEdt => "Roles EDT (name_rol_edt)",
        TacticalCatalogType.FuentePvlo => "Fuente Plan de Vuelo (fuentePvlo)",
        TacticalCatalogType.RolSistema => "Roles del Sistema (rol)",
        _ => catalogType.ToString()
    };
}