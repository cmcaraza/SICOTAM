# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0` (Fase 0 cerrada en `79a074c` + `sicotam_v1.0.0_GPSyBFT` + Fase 2 integrada en `b36215c`)
- **Subrama de fase:** `simedt_v2.0.0_fase4`
- **Fase en curso:** Fase 4 (`simedt-wan-cot-ux`) — **Código completo (MB 4.1 – MB 4.7)**; compilación verificada en Visual Studio (**0 errores**) y pruebas locales en **Motorola G56** aprobadas (detección Tailscale `tun0`/`tun1` `100.78.206.110`, conmutación atómica a Solo WAN `:5006` deteniendo `:10011`, POI rápido `PRIORIDAD 1`, ciclo BFT, alerta COT `> 20 s` sin failover automático y recuperación de túnel).
- **Compuertas diferidas (dependen de Ubuntu / campo):**
  - Compuerta RF cruzada Fase 2 contra **ITZAMNÁ** (`:5005` y factor de radio AOI `CÍRCULO`).
  - **Compuerta Solo WAN Fase 4 pendiente:** prueba WAN cruzada contra **ITZAMNÁ COT Hub** (`100.88.181.120:5006` + Fan-Out) hasta completar Fase 1 y Fase 3 en Ubuntu.

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Cerrada e integrada (`79a074c`)** | Contrato `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`) compilados con 0 errores e integrados en `simedt_v2.0.0` junto con `sicotam_v1.0.0_GPSyBFT` (`OwnPositionBftService`). |
| **Fase 2** | `simedt-rf-core-fixes` | **Integrada en `simedt_v2.0.0` (Compuerta RF pendiente)** | MB 2.1 – MB 2.11 compilados con **0 errores** en Visual Studio y validados en **Motorola G56**: constantes centrales (`ItdlConstants`), timeout presencia `40 s` (`5–300 s`, `>= 3 × HB`) en `Preferences`/`SettingsPage` con ajustes en caliente desde `ENLACE`, CSV 9 columnas, 3 índices aislados en RAM (`ipHost`, `ipWan`, `id_tactico`), `NodeStatusFlag` base, `ActiveNodeState` con barrido `1 s`, `IdTacticoRemitente` en TX/BD, FGS `TypeLocation`, GNSS `<= 20 m`, filtro helicóptero `110 m/s`, rutas completas + *Douglas-Peucker*, flecha estable (`0.8`/`1.5 m/s`), `VER HISTORIAL` (+30) y `BFT ON/OFF/BLOQ`. |
| **Fase 4** | `simedt-wan-cot-ux` | **Código completo (Compilación VS 0 errores y prueba local G56 aprobada — Compuerta WAN contra ITZAMNÁ COT pendiente)** | **MB 4.1 – MB 4.7 validados en Visual Studio (0 errores) y Motorola G56** (detección Tailscale `tun0`/`tun1` `100.78.206.110`, conmutación atómica a Solo WAN `:5006` deteniendo `:10011`, POI rápido `PRIORIDAD 1`, ciclo BFT, alerta COT `> 20 s` sin failover automático y recuperación de túnel). **MB 4.1:** `IWanNetworkMonitorService`, `NoOpWanNetworkMonitorService`, `AndroidWanNetworkMonitorService` (`TRANSPORT_VPN` sin `NET_CAPABILITY_NOT_VPN`, CGNAT `100.64.0.0/10` en `tun0`/`tun1`, `CONNECT_VPN`/`DISCONNECT_VPN` con `try/catch` y respaldo `TryOpenTailscaleApp()`). **MB 4.2:** `<queries>` para `com.tailscale.ipn` en `AndroidManifest.xml`, `ItdlLinkMode`/`WanPort` (`5006`) en `ItdlNetworkOptions`, `UdpWanUnicastTransport` (`IPAddress.Any:5006` con `ReuseAddress`, sin `BindSocket` Wi-Fi, retargeting COT en caliente). **MB 4.3:** `WanPort` persistido y validado contra colisión con `:5005` y `:10011`. **MB 4.4:** `Puerto WAN (UDP)` en `SettingsPage` + `ItdlDataLinkController` dual `Solo RF`/`Solo WAN` (reinicio atómico, Mapa 1/Mapa 2 aislados, `NODE_STATUS_ONLINE\|NODE_STATUS_WAN` sin `RF`, watchdog COT `> 20 s` solo alerta sin failover automático, anti-eco estricto por `id_tactico`). **MB 4.5:** DI en `MauiProgram`, BFT compatible con `LocalIdTactico` en WAN, `MainViewModel` con `Solo RF ↔ Solo WAN` (detiene `:10011` y fuerza GPS Interno en Solo WAN), botones 1-toque `COT PRINCIPAL`/`COT SECUNDARIO` desde `GetWanHubNode(1\|2)` y controles Tailscale. **MB 4.6–4.7:** Insignias NetSA `[RF] [WAN] [HUB] [GW] [BFT]` en lista ONLINE, barra de 6 atajos rápidos en `CHAT`, `CONFIRMAR RX` (`CONFIRMO RX: <Título>`) y autor real (`REMITENTE:` vía Mapa 3) en Fichas Tácticas, botón rápido `+ POI` (`DISTINTIVO_yyMMdd_HHmmss` UTC máx. 50 chars, `"PRIORIDAD 1"`, solo guardado local OPSEC sin TX automático ni edición) en Ficha `MI POSICIÓN` y panel `GPS`. **Pendiente:** compuerta WAN cruzada contra ITZAMNÁ COT (`100.88.181.120:5006` + Fan-Out) tras completar Fase 1 y Fase 3 en Ubuntu. |
| **Fase 5** | `gateway-rf-wan-release` | Pendiente | Pasarela `RF + WAN`, caché IV 12 B, bit `GATEWAY`, alerta doble pasarela, ICD y `git tag v2.0.0`. |
| **Fase 6** | `tactical-edit-upsert` | Pendiente | Edición / Update táctico conservando `id_tactico` (bloqueo estricto a `IsOwnUnit` y trazas amigas). |

---

## Archivos Tocados en Fase 4 (`simedt_v2.0.0_fase4`)
- `Services/IWanNetworkMonitorService.cs` *(nuevo)*
- `Services/NoOpWanNetworkMonitorService.cs` *(nuevo)*
- `Platforms/Android/AndroidWanNetworkMonitorService.cs` *(nuevo)*
- `Platforms/Android/AndroidManifest.xml`
- `Protocol/ItdlNetworkOptions.cs`
- `Protocol/UdpWanUnicastTransport.cs` *(nuevo)*
- `Services/INetworkSettingsService.cs`
- `Services/PreferencesNetworkSettingsService.cs`
- `ViewModels/SettingsViewModel.cs`
- `Views/SettingsPage.xaml`
- `Protocol/IItdlController.cs`
- `Protocol/ItdlDataLinkController.cs`
- `MauiProgram.cs`
- `Services/OwnPositionBftService.cs`
- `ViewModels/MainViewModel.cs`
- `Models/TacticalCopModels.cs`
- `ViewModels/ChatViewModel.cs`
- `ViewModels/CopViewModel.cs`
- `MainPage.xaml`
- `docs/ESTADO_FASES.md`

---

## Siguiente Paso Inmediato
1. Realizar staging quirúrgico archivo por archivo (los 20 archivos listados arriba) y commit en `simedt_v2.0.0_fase4` cuando el operador lo indique.
2. Completar **Fase 1** y **Fase 3** en **ITZAMNÁ (Ubuntu)** para levantar el COT Hub en `100.88.181.120:5006`.
3. Ejecutar la **Compuerta Solo WAN Fase 4** (Motorola G56 `100.78.206.110` ↔ ITZAMNÁ COT `100.88.181.120:5006` + Fan-Out hacia un 2.º equipo WAN) y la **Compuerta RF Fase 2** (`:5005` + factor de radio AOI) antes de avanzar a **Fase 5 (`gateway-rf-wan-release`)**.
