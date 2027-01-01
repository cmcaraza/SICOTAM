# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0` (Fase 0 cerrada en `79a074c` + `sicotam_v1.0.0_GPSyBFT` + Fase 2 integrada en `b36215c` + Fase 4 integrada en `5366cba`)
- **Subrama de fase:** `simedt_v2.0.0_fase5`
- **Fase en curso:** Fase 5 (`gateway-rf-wan-release`, lado SIMEDT) — **Código completo (MB 5.1 – MB 5.5)**; compilación verificada en Visual Studio (**0 errores**) y smoke test local en **Motorola G56** aprobado (conmutación atómica a modo `RF + WAN` con detalle independiente de `:5005` y `:5006`, GPS Externo y listener NMEA `:10011` disponibles, BFT con etiqueta `RF+WAN`, resiliencia ante caída parcial sin tumbar el enlace sano y log deduplicado sin entradas repetidas `[WAN]/[ITDL]`).
- **Compuertas y cierres pendientes (hasta completar Fase 6 SIMEDT, Fases 1/3/5 ITZAMNÁ y pruebas de campo con radios Harris):**
  - Compuerta RF cruzada Fase 2 contra **ITZAMNÁ** (`:5005` y factor de radio AOI `CÍRCULO`).
  - Compuerta Solo WAN Fase 4 contra **ITZAMNÁ COT Hub** (`100.88.181.120:5006` + Fan-Out).
  - **Compuerta física de pasarela `RF ↔ WAN` Fase 5 contra ITZAMNÁ** (pruebas de campo con radios Harris), **cierre del ICD oficial ITDL v2.0.0**, fusión a `main` y **`git tag -a v2.0.0`**.

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Cerrada e integrada (`79a074c`)** | Contrato `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`) compilados con 0 errores e integrados en `simedt_v2.0.0` junto con `sicotam_v1.0.0_GPSyBFT` (`OwnPositionBftService`). |
| **Fase 2** | `simedt-rf-core-fixes` | **Integrada en `simedt_v2.0.0` (`b36215c`, Compuerta RF pendiente)** | MB 2.1 – MB 2.11 compilados con **0 errores** en Visual Studio y validados en **Motorola G56**: constantes centrales (`ItdlConstants`), timeout presencia `40 s` (`5–300 s`, `>= 3 × HB`) en `Preferences`/`SettingsPage` con ajustes en caliente desde `ENLACE`, CSV 9 columnas, 3 índices aislados en RAM (`ipHost`, `ipWan`, `id_tactico`), `NodeStatusFlag` base, `ActiveNodeState` con barrido `1 s`, `IdTacticoRemitente` en TX/BD, FGS `TypeLocation`, GNSS `<= 20 m`, filtro helicóptero `110 m/s`, rutas completas + *Douglas-Peucker*, flecha estable (`0.8`/`1.5 m/s`), `VER HISTORIAL` (+30) y `BFT ON/OFF/BLOQ`. |
| **Fase 4** | `simedt-wan-cot-ux` | **Integrada en `simedt_v2.0.0` (`5366cba`, Compuerta WAN contra ITZAMNÁ COT pendiente)** | MB 4.1 – MB 4.7 compilados con **0 errores** en Visual Studio y aprobados en **Motorola G56** (`tun0`/`tun1` `100.78.206.110`, conmutación atómica a Solo WAN `:5006` deteniendo `:10011`, selector 1-toque `COT PRINCIPAL`/`COT SECUNDARIO`, atajos de chat, POI rápido `PRIORIDAD 1`, ciclo BFT, alerta COT `> 20 s` sin failover automático y NetSA `[RF] [WAN] [HUB] [GW] [BFT]`). |
| **Fase 5** | `gateway-rf-wan-release` | **Código SIMEDT completo (Compilación VS 0 errores y smoke test local G56 aprobado — Compuerta física `RF ↔ WAN` contra ITZAMNÁ, cierre del ICD y `git tag v2.0.0` pendientes)** | **MB 5.1 – MB 5.5 validados en Visual Studio (0 errores) y smoke test local en Motorola G56 aprobado** (conmutación atómica a `RF + WAN` con detalle independiente de `:5005` y `:5006`, GPS Externo y listener NMEA `:10011` disponibles, BFT con etiqueta `RF+WAN`, resiliencia ante caída parcial sin tumbar el enlace sano y log deduplicado sin entradas repetidas `[WAN]/[ITDL]`). **MB 5.1:** `ItdlLinkMode.RfWan`, `IvDeduplicationCache` (clave por valor `readonly record struct IvKey(ulong High, uint Low)` de 12 B, reloj monotónico `Environment.TickCount64`, TTL `10 s`, cota defensiva `4096`), propiedades/evento de pasarela y doble pasarela en `IItdlController`. **MB 5.2:** `ItdlDataLinkController` con arranque/parada independientes por dominio (`:5005` RF + `:5006` WAN) y resiliencia ante caídas parciales, verificación de identidad coherente Mapa 1/Mapa 2 (*fail-closed*) y relevo en emergencia para cualquier nodo con `ip_host` e `ip_wan` en CSV, `NODE_STATUS_GATEWAY` solo cuando `IsRfRunning && IsWanRunning`, TX dual sin duplicados con pre-registro de IV, puenteo `RF ↔ WAN` raw byte-a-byte (*Split Horizon* estricto + AES-256-GCM/AAD + Mapas 1/2/3 + retrocompatibilidad `id_tactico_remitente` vacío en Track/POI/AOI), watchdog COT activo en `RfWan` y detección de **Doble Pasarela RF** (`totalRfGateways >= 2` en `RF+WAN` y `Solo RF`, auto-limpieza `< 2`, log `GW-ALERT` solo en transiciones, sin failover automático). **MB 5.3:** etiqueta `RF+WAN (GW/SOLO RF/SOLO WAN)` en `OwnPositionBftService` y eliminación del log duplicado `[WAN]/[ITDL]` en `LogViewModel`. **MB 5.4 – MB 5.5:** `MainViewModel` y `MainPage.xaml` con activación `RF+WAN` manteniendo NMEA `:10011` y GPS Externo disponibles (BFT bloqueado solo con GPS Externo), rotación de plan dual, badge ámbar `RF+WAN`, detalle dual RF/WAN en `ENLACE` y banners apilados de Doble Pasarela RF + COT en HUD y `ENLACE`. **Pendiente:** compuerta física de pasarela `RF ↔ WAN` contra ITZAMNÁ, cierre del ICD y `git tag v2.0.0` hasta completar Fase 6 (SIMEDT), Fases 1/3/5 (ITZAMNÁ) y pruebas de campo con radios Harris. |
| **Fase 6** | `tactical-edit-upsert` | Pendiente | Edición / Update táctico conservando `id_tactico` (bloqueo estricto a `IsOwnUnit` y trazas amigas). |

---

## Archivos Tocados en Fase 5 (`simedt_v2.0.0_fase5`)
- `Protocol/ItdlNetworkOptions.cs`
- `Protocol/IvDeduplicationCache.cs` *(nuevo)*
- `Protocol/IItdlController.cs`
- `Protocol/ItdlDataLinkController.cs`
- `Services/OwnPositionBftService.cs`
- `ViewModels/LogViewModel.cs`
- `ViewModels/MainViewModel.cs`
- `MainPage.xaml`
- `docs/ESTADO_FASES.md`

---

## Siguiente Paso Inmediato
1. Realizar staging quirúrgico archivo por archivo (los 9 archivos listados arriba) y commit en `simedt_v2.0.0_fase5` (sin fusionar a `main`, sin crear `git tag v2.0.0` y sin cerrar el ICD todavía).
2. Continuar con **Fase 6 (`tactical-edit-upsert`)** en SIMEDT y **Fases 1 / 3 / 5** en **ITZAMNÁ (Ubuntu)**.
3. Ejecutar en campo con radios Harris las compuertas físicas `RF`, `WAN` y **pasarela `RF ↔ WAN`** contra **ITZAMNÁ** para proceder al cierre del **ICD oficial ITDL v2.0.0**, fusión a `main` y `git tag -a v2.0.0`.
