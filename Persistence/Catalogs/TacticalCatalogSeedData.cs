namespace SICOTAM.Persistence.Catalogs;

internal static class TacticalCatalogSeedData
{
    public sealed record SeedCatalogEntry(
        TacticalCatalogType CatalogType,
        int SourceId,
        string Descripcion);

    public sealed record MysqlHashVector(
        TacticalCatalogType CatalogType,
        string Descripcion,
        string ExpectedHashHex);

    /// <summary>
    /// Vectores reales extraídos de itzamnaDb (ASCII, LATIN1 con acentos y UTF-8 con acentos)
    /// para autoverificar paridad bit a bit con MySQL al arrancar SICOTAM.
    /// </summary>
    public static readonly IReadOnlyList<MysqlHashVector> VerificationVectors =
    [
        new(TacticalCatalogType.DimencionBatalla, "AIRE", "8958218FC6C9CF8626591B1590965B38F0E8CED9999BA3768756099752B86241"),
        new(TacticalCatalogType.ClassTrack, "TRAZA DE INTERÉS", "1668A5ADF6DD7AF66910F746271D9BC44EB30F070AACCC508A9EFFFE57781AC2"),
        new(TacticalCatalogType.ClassAoi, "ÁREA DE INTERÉS", "52620DC30003C69DFBA12F595BEDDCCDD38C123585A4863B1E03E546EF08CE2A"),
        new(TacticalCatalogType.FuenteTrack, "UNKNOWN", "23759997B3C59884DC4C0FF5320D6301B0E7F63BF0F6483A7B54D7D43BC5CCD1"),
        new(TacticalCatalogType.FuentePoiAoi, "ITDL", "3648ADD1410D97897CCDE53076E98BB6CC729A88E16E7B3737905734DB13B059"),
        new(TacticalCatalogType.RolSistema, "JEFE MISIÓN", "94D01FC4375361169ABD8966E513DFEFD6978D32687E388BCBD81436C5AC1F5C")
    ];

    public static readonly IReadOnlyList<SeedCatalogEntry> Entries =
    [
        // DimencionBatalla (3)
        new(TacticalCatalogType.DimencionBatalla, 1, "AIRE"),
        new(TacticalCatalogType.DimencionBatalla, 2, "MAR"),
        new(TacticalCatalogType.DimencionBatalla, 3, "TIERRA"),

        // class_track (27)
        new(TacticalCatalogType.ClassTrack, 1, "AMIGO"),
        new(TacticalCatalogType.ClassTrack, 2, "POSIBLE AMIGO"),
        new(TacticalCatalogType.ClassTrack, 3, "INTERCEPTOR"),
        new(TacticalCatalogType.ClassTrack, 4, "BOOSTER"),
        new(TacticalCatalogType.ClassTrack, 5, "FRIENDLY"),
        new(TacticalCatalogType.ClassTrack, 6, "HOOTER"),
        new(TacticalCatalogType.ClassTrack, 7, "PLAYMATE"),
        new(TacticalCatalogType.ClassTrack, 8, "SHOOTER"),
        new(TacticalCatalogType.ClassTrack, 9, "SNEAKER"),
        new(TacticalCatalogType.ClassTrack, 10, "TRAZA DE INTERÉS"),
        new(TacticalCatalogType.ClassTrack, 11, "VUELO NO AUTORIZADO"),
        new(TacticalCatalogType.ClassTrack, 12, "VUELO CLANDESTINO"),
        new(TacticalCatalogType.ClassTrack, 13, "HOSTILE"),
        new(TacticalCatalogType.ClassTrack, 14, "BANDIT"),
        new(TacticalCatalogType.ClassTrack, 15, "FAKER"),
        new(TacticalCatalogType.ClassTrack, 16, "INTRUDER"),
        new(TacticalCatalogType.ClassTrack, 17, "ROBBER"),
        new(TacticalCatalogType.ClassTrack, 18, "STALKER"),
        new(TacticalCatalogType.ClassTrack, 19, "STRANGER"),
        new(TacticalCatalogType.ClassTrack, 20, "SUSPECT"),
        new(TacticalCatalogType.ClassTrack, 21, "VAMPIRE"),
        new(TacticalCatalogType.ClassTrack, 22, "BOGEY"),
        new(TacticalCatalogType.ClassTrack, 23, "LAME DUCK"),
        new(TacticalCatalogType.ClassTrack, 24, "SKUNK"),
        new(TacticalCatalogType.ClassTrack, 25, "MOVER"),
        new(TacticalCatalogType.ClassTrack, 26, "NEUTRAL"),
        new(TacticalCatalogType.ClassTrack, 28, "UNIDADPROPIA"),

        // track_identity (6)
        new(TacticalCatalogType.TrackIdentity, 1, "DESCONOCIDO"),
        new(TacticalCatalogType.TrackIdentity, 2, "AMIGO"),
        new(TacticalCatalogType.TrackIdentity, 3, "ENEMIGO"),
        new(TacticalCatalogType.TrackIdentity, 4, "HOSTIL"),
        new(TacticalCatalogType.TrackIdentity, 5, "ERIEYE"),
        new(TacticalCatalogType.TrackIdentity, 9, "NEUTRAL"),

        // fuente (13)
        new(TacticalCatalogType.FuenteTrack, 1, "MANUAL TRACK"),
        new(TacticalCatalogType.FuenteTrack, 2, "PSR"),
        new(TacticalCatalogType.FuenteTrack, 3, "SSR"),
        new(TacticalCatalogType.FuenteTrack, 4, "SSR+PSR"),
        new(TacticalCatalogType.FuenteTrack, 5, "PSR+ADS-B"),
        new(TacticalCatalogType.FuenteTrack, 6, "ADS-B"),
        new(TacticalCatalogType.FuenteTrack, 7, "SSR+ADS-B"),
        new(TacticalCatalogType.FuenteTrack, 8, "PSR+SSR+ADS-B"),
        new(TacticalCatalogType.FuenteTrack, 9, "UNKNOWN"),
        new(TacticalCatalogType.FuenteTrack, 10, "MTDL"),
        new(TacticalCatalogType.FuenteTrack, 11, "CMCA"),
        new(TacticalCatalogType.FuenteTrack, 12, "HARRIS"),
        new(TacticalCatalogType.FuenteTrack, 13, "ITDL"),

        // class_POI (4)
        new(TacticalCatalogType.ClassPoi, 1, "PRIORIDAD 1"),
        new(TacticalCatalogType.ClassPoi, 2, "PRIORIDAD 2"),
        new(TacticalCatalogType.ClassPoi, 3, "PRIORIDAD 3"),
        new(TacticalCatalogType.ClassPoi, 4, "BLOQUEO"),

        // class_AOI (8)
        new(TacticalCatalogType.ClassAoi, 1, "ÁREA DE INTERÉS"),
        new(TacticalCatalogType.ClassAoi, 2, "PLANTIO"),
        new(TacticalCatalogType.ClassAoi, 3, "CAMPAMENTO"),
        new(TacticalCatalogType.ClassAoi, 4, "ADIESTRAMIENTO"),
        new(TacticalCatalogType.ClassAoi, 5, "INCENDIO"),
        new(TacticalCatalogType.ClassAoi, 6, "INUNDACION"),
        new(TacticalCatalogType.ClassAoi, 7, "ZONA DE IDENTIFICACIÓN DE DEFENSA AÉREA"),
        new(TacticalCatalogType.ClassAoi, 8, "ZONA DE VIGILANCIA Y PROTECCIÓN DEL ESPACIO AÉREO"),

        // type_AOI (4)
        new(TacticalCatalogType.TypeAoi, 1, "CIRCULO"),
        new(TacticalCatalogType.TypeAoi, 2, "RECTANGULO"),
        new(TacticalCatalogType.TypeAoi, 3, "POLIGONO"),
        new(TacticalCatalogType.TypeAoi, 4, "POLILINEA"),

        // fuentePOIAOI (4)
        new(TacticalCatalogType.FuentePoiAoi, 1, "MANUAL"),
        new(TacticalCatalogType.FuentePoiAoi, 2, "C4ISR"),
        new(TacticalCatalogType.FuentePoiAoi, 3, "C2 SAAB"),
        new(TacticalCatalogType.FuentePoiAoi, 4, "ITDL"),

        // name_rol_edt (6)
        new(TacticalCatalogType.NameRolEdt, 1, "TLATOANI"),
        new(TacticalCatalogType.NameRolEdt, 2, "PAINANI"),
        new(TacticalCatalogType.NameRolEdt, 3, "HOLKAN"),
        new(TacticalCatalogType.NameRolEdt, 4, "DESCONOCIDO"),
        new(TacticalCatalogType.NameRolEdt, 5, "COT"),
        new(TacticalCatalogType.NameRolEdt, 6, "HALCON"),

        // fuentePvlo (2)
        new(TacticalCatalogType.FuentePvlo, 1, "MANUAL"),
        new(TacticalCatalogType.FuentePvlo, 2, "EXTERNA"),

        // rol (3)
        new(TacticalCatalogType.RolSistema, 1, "JEFE MISIÓN"),
        new(TacticalCatalogType.RolSistema, 2, "OPERADOR RADAR"),
        new(TacticalCatalogType.RolSistema, 3, "OPERADOR DE COMMS")
    ];

    public static readonly IReadOnlyList<(int Id, int IdCategory, int IdDimBat)> CategoryDimLinks =
    [
        (1,1,1),(2,1,2),(3,1,3),(4,2,1),(5,2,2),(6,2,3),(7,3,1),(8,3,2),(9,3,3),(10,4,1),
        (11,5,1),(12,5,2),(13,5,3),(14,6,1),(15,6,2),(16,6,3),(17,7,1),(18,8,1),(19,8,2),(20,8,3),
        (21,9,1),(22,9,2),(23,9,3),(24,10,1),(25,11,1),(26,12,1),(27,13,1),(28,13,2),(29,13,3),
        (30,14,1),(31,14,2),(32,14,3),(33,15,1),(34,15,2),(35,15,3),(36,16,1),(37,16,2),(38,16,3),
        (39,17,1),(40,17,2),(41,17,3),(42,18,1),(43,18,2),(44,18,3),(45,19,1),(46,19,2),(47,19,3),
        (48,20,1),(49,20,2),(50,20,3),(51,21,1),(52,21,2),(53,22,1),(54,22,2),(55,22,3),(56,23,1),
        (57,24,2),(58,24,3),(59,25,3),(60,26,1),(61,26,2),(62,26,3),(64,28,1),(65,28,3)
    ];

    public static readonly IReadOnlyList<(int Id, int IdCategoryTk, int IdIdentidadTk)> TrackUnionIdentityLinks =
    [
        (1,1,2),(2,2,2),(3,3,2),(4,4,1),(5,4,2),(6,4,4),(7,4,9),(8,5,2),(9,5,9),(10,6,2),
        (11,7,2),(12,7,9),(13,8,1),(14,8,2),(15,8,4),(16,9,1),(17,9,2),(18,9,4),(19,9,9),
        (20,10,4),(21,11,4),(22,12,4),(23,13,4),(24,14,4),(25,15,4),(26,16,4),(27,17,4),(28,18,4),
        (29,19,1),(30,19,4),(31,19,9),(32,20,4),(33,21,4),(34,22,1),(35,23,1),(36,24,1),(37,25,1),
        (38,26,9),(39,28,2)
    ];
}