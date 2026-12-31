# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0` (Fase 0 cerrada en `79a074c` + `sicotam_v1.0.0_GPSyBFT` integrado vía `sicotam_v1.0.0_QA`)
- **Subrama de fase:** `simedt_v2.0.0_fase2`
- **Fase en curso:** Fase 2 (`simedt-rf-core-fixes`) — **Código completo (MB 2.1 – MB 2.11)**, pendiente compilación final en Visual Studio (`0 errores`), staging quirúrgico/commit y compuerta RF `:5005` contra ITZAMNÁ
- **Última compilación verificada en Visual Studio:** `0 errores` tras MB 2.1–2.7 (incluyendo ajuste quirúrgico de `AndroidGpsService` e `ItdlForegroundService`). Pendiente verificación final tras MB 2.8–2.11.

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Cerrada e integrada (`79a074c`)** | Contrato `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`) compilados con 0 errores e integrados en `simedt_v2.0.0` junto con `sicotam_v1.0.0_GPSyBFT` (`OwnPositionBftService`). |
| **Fase 2** | `simedt-rf-core-fixes` | **En verificación (MB 2.1 – MB 2.11 aplicados)** | Constantes centrales (`ItdlConstants`), timeout presencia `40 s` (`5–300 s`, `>= 3 × HB`) en `Preferences`/`SettingsPage` con ajustes en caliente, CSV 9 columnas (tolerante `RF_WAN`/`RF/WAN`, retrocompatible 7 cols), 3 índices aislados en RAM (`ipHost`, `ipWan`, `id_tactico`), `NodeStatusFlag` (`ONLINE\|RF\|BFT_TX`), `ActiveNodeState` con barrido `1 s`, `IdTacticoRemitente` en TX/BD, FGS `TypeLocation` blindado sin solicitud automática de `LocationAlways`, GNSS unificado `<= 20 m`, filtro helicóptero `110 m/s`, rutas completas + *Douglas-Peucker* en memoria, brújula desactivada + flecha estable (`0.8`/`1.5 m/s`), `VER HISTORIAL` (+30) en Chat y botón `BFT ON/OFF/BLOQ` en Ficha `MI POSICIÓN`. **Compuerta RF `:5005` contra ITZAMNÁ y validación de factor AOI (`1000.0`) diferidas.** |
| **Fase 4** | `simedt-wan-cot-ux` | Pendiente | Depende de cierre de Fase 2 y Fase 3 (ITZAMNÁ WAN Hub). |
| **Fase 5** | `gateway-rf-wan-release` | Pendiente | Pasarela `RF + WAN`, ICD y `git tag v2.0.0`. |
| **Fase 6** | `tactical-edit-upsert` | Pendiente | Edición / Update táctico conservando `id_tactico`. |

---

## Siguiente Micro-Bloque Inmediato
1. Ejecutar **Compilar → Recompilar solución** en Visual Studio sobre `simedt_v2.0.0_fase2` y confirmar **`0 errores`**.
2. Revisar `git status --short` y ejecutar staging quirúrgico archivo por archivo + commit de Fase 2 (`feat(fase2/simedt-rf-core-fixes): ...`) bajo confirmación explícita del operador.
3. Dejar registrada la **Compuerta RF `:5005` contra ITZAMNÁ** (incluyendo validación del factor de radio AOI `1000.0`) para las pruebas cruzadas programadas.
