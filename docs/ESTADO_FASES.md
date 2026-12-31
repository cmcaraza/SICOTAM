# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0` (Fase 0 cerrada en `79a074c` + `sicotam_v1.0.0_GPSyBFT` integrado vía `sicotam_v1.0.0_QA`)
- **Subrama de fase:** `simedt_v2.0.0_fase2`
- **Fase en curso:** Fase 2 (`simedt-rf-core-fixes`) — **Código completo (MB 2.1 – MB 2.11)**; compilación verificada en Visual Studio (**0 errores**) y pruebas locales en **Motorola G56** aprobadas (incluyendo ajustes en caliente desde `ENLACE` y Timeout de Presencia en `40 s`).
- **Pendiente para cierre de compuerta Fase 2:** Prueba RF cruzada contra **ITZAMNÁ** (`:5005` y validación del factor de radio en AOIs `CÍRCULO`, actualmente `1000.0`) programada para pruebas de campo (**4–7 ene**).

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Cerrada e integrada (`79a074c`)** | Contrato `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`) compilados con 0 errores e integrados en `simedt_v2.0.0` junto con `sicotam_v1.0.0_GPSyBFT` (`OwnPositionBftService`). |
| **Fase 2** | `simedt-rf-core-fixes` | **Código completo (Compuerta RF pendiente: 4–7 ene)** | MB 2.1 – MB 2.11 compilados con **0 errores** en Visual Studio y validados en **Motorola G56**: constantes centrales (`ItdlConstants`), timeout presencia `40 s` (`5–300 s`, `>= 3 × HB`) en `Preferences`/`SettingsPage` con ajustes en caliente desde `ENLACE`, CSV 9 columnas (tolerante `RF_WAN`/`RF/WAN`, retrocompatible 7 cols), 3 índices aislados en RAM (`ipHost`, `ipWan`, `id_tactico`), `NodeStatusFlag` (`ONLINE\|RF\|BFT_TX`), `ActiveNodeState` con barrido `1 s`, `IdTacticoRemitente` en TX/BD, FGS `TypeLocation` blindado sin solicitud automática de `LocationAlways`, GNSS unificado `<= 20 m`, filtro helicóptero `110 m/s`, rutas completas + *Douglas-Peucker* en memoria, brújula desactivada + flecha estable (`0.8`/`1.5 m/s`), `VER HISTORIAL` (+30) en Chat y botón `BFT ON/OFF/BLOQ` en Ficha `MI POSICIÓN`. **Pendiente:** compuerta RF cruzada contra ITZAMNÁ (`:5005` y validación del factor de radio AOI) en pruebas de campo (4–7 ene). |
| **Fase 4** | `simedt-wan-cot-ux` | Pendiente | Depende de Fase 2 y Fase 3 (ITZAMNÁ WAN Hub). |
| **Fase 5** | `gateway-rf-wan-release` | Pendiente | Pasarela `RF + WAN`, ICD y `git tag v2.0.0`. |
| **Fase 6** | `tactical-edit-upsert` | Pendiente | Edición / Update táctico conservando `id_tactico`. |

---

## Siguiente Paso Inmediato
1. Realizar staging quirúrgico y commit en `simedt_v2.0.0_fase2` (29 archivos, incluyendo este `docs/ESTADO_FASES.md`).
2. Ejecutar la **Compuerta RF contra ITZAMNÁ** (`:5005` + validación del factor de radio en AOIs `CÍRCULO`) durante las pruebas de campo del **4–7 ene** antes de fusionar el cierre definitivo de Fase 2 o avanzar a Fase 4 (`simedt-wan-cot-ux`).
