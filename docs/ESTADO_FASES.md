# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0` (Fase 0 cerrada en `79a074c` + `sicotam_v1.0.0_GPSyBFT` + Fase 2 integrada en `b36215c` + Fase 4 integrada en `5366cba` + Fase 5 integrada en `388b05f`)
- **Subrama de fase:** `simedt_v2.0.0_fase6`
- **Fase en curso:** Fase 6 (`tactical-edit-upsert`, lado SIMEDT) — **Código completo (MB 6.1 – MB 6.4)**; compilación verificada en Visual Studio (**0 errores**) y smoke test local en **Motorola G56** aprobado (candado doctrinal en doble barrera bloqueando `IsOwnUnit`, Mapa 3 / Plan CSV y clase `UNIDADPROPIA`; edición/reclasificación de trazas externas con bloqueo exclusivo a `UNIDADPROPIA`; edición de POIs manuales/`+ POI`/ITDL y AOIs `CÍRCULO`/`POLÍGONO`/`POLILÍNEA` sin `RECTÁNGULO` preservando `id_tactico` de 32 B y forma geométrica; UPSERT en SQLCipher + Mapsui sin duplicados ni TX automático por OPSEC; y limpieza garantizada del modo edición al guardar/cancelar/cerrar).
- **Compuertas y cierres pendientes (hasta completar Fases 1/3/5 en ITZAMNÁ/Ubuntu y pruebas de campo con radios Harris):**
  - Compuerta RF cruzada Fase 2 contra **ITZAMNÁ** (`:5005` y factor de radio AOI `CÍRCULO`).
  - Compuerta Solo WAN Fase 4 contra **ITZAMNÁ COT Hub** (`100.88.181.120:5006` + Fan-Out).
  - **Compuerta física de pasarela `RF ↔ WAN` Fase 5 contra ITZAMNÁ** (pruebas de campo con radios Harris).
  - **Validación cruzada Fase 6 de `UPSERT` por `id_tactico` contra MySQL de ITZAMNÁ** tras retransmitir explícitamente con `TX ITDL`.
  - **Cierre del ICD oficial ITDL v2.0.0**, fusión a `main` y **`git tag -a v2.0.0`**.

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Cerrada e integrada (`79a074c`)** | Contrato `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`) compilados con 0 errores e integrados en `simedt_v2.0.0` junto con `sicotam_v1.0.0_GPSyBFT` (`OwnPositionBftService`). |
| **Fase 2** | `simedt-rf-core-fixes` | **Integrada en `simedt_v2.0.0` (`b36215c`, Compuerta RF pendiente)** | MB 2.1 – MB 2.11 compilados con **0 errores** en Visual Studio y validados en **Motorola G56**: constantes centrales (`ItdlConstants`), timeout presencia `40 s` (`5–300 s`, `>= 3 × HB`) en `Preferences`/`SettingsPage` con ajustes en caliente desde `ENLACE`, CSV 9 columnas, 3 índices aislados en RAM (`ipHost`, `ipWan`, `id_tactico`), `NodeStatusFlag` base, `ActiveNodeState` con barrido `1 s`, `IdTacticoRemitente` en TX/BD, FGS `TypeLocation`, GNSS `<= 20 m`, filtro helicóptero `110 m/s`, rutas completas + *Douglas-Peucker*, flecha estable (`0.8`/`1.5 m/s`), `VER HISTORIAL` (+30) y `BFT ON/OFF/BLOQ`. |
| **Fase 4** | `simedt-wan-cot-ux` | **Integrada en `simedt_v2.0.0` (`5366cba`, Compuerta WAN contra ITZAMNÁ COT pendiente)** | MB 4.1 – MB 4.7 compilados con **0 errores** en Visual Studio y aprobados en **Motorola G56** (`tun0`/`tun1` `100.78.206.110`, conmutación atómica a Solo WAN `:5006` deteniendo `:10011`, selector 1-toque `COT PRINCIPAL`/`COT SECUNDARIO`, atajos de chat, POI rápido `PRIORIDAD 1`, ciclo BFT, alerta COT `> 20 s` sin failover automático y NetSA `[RF] [WAN] [HUB] [GW] [BFT]`). |
| **Fase 5** | `gateway-rf-wan-release` | **Integrada en `simedt_v2.0.0` (`388b05f`, Compuerta física `RF ↔ WAN`, ICD y `git tag v2.0.0` pendientes)** | MB 5.1 – MB 5.5 compilados con **0 errores** en Visual Studio y aprobados en smoke test local en **Motorola G56**: `ItdlLinkMode.RfWan`, `IvDeduplicationCache` (`12 B`, TTL `10 s`), arranque/parada independientes `:5005` + `:5006` con resiliencia ante caída parcial, verificación coherente Mapa 1/Mapa 2 (*fail-closed*), `NODE_STATUS_GATEWAY` solo con ambos enlaces arriba, puenteo raw *Split Horizon* + AES-256-GCM/AAD, alerta de Doble Pasarela RF, etiqueta `RF+WAN` en BFT, log deduplicado y NMEA `:10011` / GPS Externo disponibles. |
| **Fase 6** | `tactical-edit-upsert` | **Código SIMEDT completo (Compilación VS 0 errores y smoke test local G56 aprobado — Validación cruzada UPSERT contra MySQL de ITZAMNÁ pendiente)** | **MB 6.1 – MB 6.4 validados en Visual Studio (0 errores) y aprobados en Motorola G56.** **MB 6.1:** política doctrinal centralizada `TacticalEditPolicy` (`Models/TacticalCopModels.cs`: bloqueo exclusivo a `IsOwnUnit`, `id_tactico` en Mapa 3 / Plan CSV y clase `UNIDADPROPIA`; solo AOIs `CÍRCULO`/`POLÍGONO`/`POLILÍNEA`, sin `RECTÁNGULO`), `CanEdit` en `CopPoiItem`/`CopAoiItem`/`TacticalSelectionCard`, y `WkbAoiDecoder.TryExtractEditableVertices` con depuración de cierre de anillo `Polygon`. **MB 6.2:** `UpsertEditableTrackAsync` en `IMissionDatabaseService`/`SqlCipherMissionDatabaseService` (candado `!IsLocal`, `UPDATE` *in-place* sobre la última fila sin duplicar ni contaminar estela) y coherencia en `Mark*TransmittedAsync`. **MB 6.3:** doble barrera en `CopViewModel` contra Mapa 3 + `UNIDADPROPIA`, opción `"Editar objeto"` en menú `⋮` y `EditSelectedObjectCommand` en Ficha Táctica, `UpdateEditableTrack/Poi/AoiAsync` conservando `id_tactico` (32 B), metadatos `Mmsi`/`CatEuroCtl`/`Mod1-3`, pasando a `IsManual = true, IsTransmitted = false` (`MANUAL` + `IdTacticoRemitente` local, sin TX automático por OPSEC); `DrawingViewModel` con precarga completa (incluyendo `DraftLayer` WKB), bloqueo de tipo de objeto y forma AOI en edición, exclusión de `UNIDADPROPIA` en `class_track` permitiendo reclasificar trazas externas entre `DESCONOCIDO`/`NEUTRAL`/`HOSTIL`/`ENEMIGO`/`AMIGO`, límites `50`/`150`/`250` chars, factor `ItdlConstants.AoiRadiusToMetersMultiplier` (`1000.0`) y limpieza segura al guardar/cancelar/cerrar; enlace en `MainViewModel` respetando `IsPickingMapPoint`. **MB 6.4:** botón `EDITAR` en Ficha Táctica (fila dedicada con scroll horizontal para móvil), banner ámbar `EDITANDO ...` + `CANCELAR`, bloqueos visuales/táctiles en `DIBUJO` y `MaxLength` en `MainPage.xaml`. |

---

## Archivos Tocados en Fase 6 (`simedt_v2.0.0_fase6`)
- `Models/TacticalCopModels.cs`
- `Mapping/WkbAoiDecoder.cs`
- `Persistence/Persistence/IMissionDatabaseService.cs`
- `Persistence/SqlCipherMissionDatabaseService.cs`
- `ViewModels/CopViewModel.cs`
- `ViewModels/DrawingViewModel.cs`
- `ViewModels/MainViewModel.cs`
- `MainPage.xaml`
- `docs/ESTADO_FASES.md`

---

## Siguiente Paso Inmediato
1. Realizar staging quirúrgico archivo por archivo (los 9 archivos listados arriba) y commit en `simedt_v2.0.0_fase6`, e integrar en `simedt_v2.0.0` (sin fusionar a `main`, sin crear `git tag v2.0.0` y sin cerrar el ICD todavía).
2. Continuar con **Fases 1 / 3 / 5** en **ITZAMNÁ (Ubuntu / C++ Qt 5.15.2 / MySQL)**.
3. Ejecutar las compuertas cruzadas contra **ITZAMNÁ** (`RF :5005`, `WAN :5006`, pasarela física `RF ↔ WAN` con radios Harris y validación cruzada de `UPSERT` por `id_tactico` en MySQL de Fase 6) para proceder al cierre del **ICD oficial ITDL v2.0.0**, fusión a `main` y `git tag -a v2.0.0`.
