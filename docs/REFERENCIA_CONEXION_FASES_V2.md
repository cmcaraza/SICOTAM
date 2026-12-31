# Referencia Rápida: Fases, Commits y Matriz de Conexión ITDL v2.0.0

Documento de consulta rápida para mantener alineados **ITZAMNÁ (Ubuntu / C++ Qt 5.15.2 / MySQL)** y **SIMEDT (Windows / .NET MAUI / SQLCipher)** durante toda la migración `v2.0.0`.

---

## 1. Mapa de Fases (0 a 6) y Nombres de Commit

| Fase | Entorno | Alcance principal | Nombre corto para commit |
| :--- | :--- | :--- | :--- |
| **Fase 0** | **Compartido** (Ubuntu → Windows) | Ramas `v2.0.0`, contrato `.proto` (`NodeStatusFlag` + `id_tactico_remitente`), CSV de 9 columnas y `docs/` | `proto-contrato-v2` |
| **Fase 1** | **ITZAMNÁ** (Ubuntu / Qt 5.15.2 / MySQL) | Fixes MySQL en `./SQLscripts/v2.0.0/`, fixes C++/Qt, CSV/RAM de 9 columnas con 3 índices, base de `NodeStatusFlag` en `Heartbeat` y bloque `<WAN>` en XML | `itdl-base-mysql-cpp` |
| **Fase 2** | **SIMEDT** (Windows / .NET MAUI / SQLCipher) | Fixes críticos RF (GPS background, ruta completa, timeout 40 s, flecha, helicóptero, ficha BFT), CSV/RAM 9 columnas, `NodeStatusFlag` base y ajustes en caliente *(compuerta RF `:5005`)* | `simedt-rf-core-fixes` |
| **Fase 3** | **ITZAMNÁ** (Ubuntu / Qt 5.15.2 / MySQL) | Modo **Solo WAN**, COT Hub Fan-Out (`:5006`) solo a nodos `ONLINE`, `ITDL_WAN`, NetSA (`NodeStatusFlag` completo) y mini-interfaz de enlace | `itzamna-wan-hub-fanout` |
| **Fase 4** | **SIMEDT** (Windows / .NET MAUI / SQLCipher) | Modo **Solo WAN** en Tailscale, selector 1-toque `COT PRINCIPAL` / `COT SECUNDARIO`, atajos de chat (`CONFIRMO RX`), botón **POI** rápido (`PRIORIDAD 1`) *(compuerta WAN `:5006`)* | `simedt-wan-cot-ux` |
| **Fase 5** | **Ambos** (Ubuntu + Windows) | **Pasarela `RF + WAN`** (*Split Horizon*, caché IV 12 B, bit `GATEWAY`, alerta de doble pasarela), cierre del ICD y `git tag v2.0.0` | `gateway-rf-wan-release` |
| **Fase 6** | **SIMEDT** (+ validación UPSERT en ITZAMNÁ) | **Edición / Update táctico** de POIs, AOIs y trazas no amigas conservando `id_tactico` (con bloqueo estricto a `IsOwnUnit` y trazas amigas) | `tactical-edit-upsert` |

**Formato de commit recomendado (Conventional Commits):**
* `feat(fase0/proto-contrato-v2): agregar NodeStatusFlag, id_tactico_remitente y CSV v2`
* `feat(fase3/itzamna-wan-hub-fanout): implementar socket WAN :5006 y Fan-Out ONLINE`
* `chore(fase5/gateway-rf-wan-release): congelar contrato y etiquetar v2.0.0`

---

## 2. Matriz Doctrinal de Conexión (`modo_comns` en CSV)

`modo_comns` define el **rol máximo autorizado** del nodo en el plan de comunicaciones. Los sockets abiertos en tiempo real dependen del modo operativo activo en el equipo (`RF`, `WAN` o `RF_WAN`).

| Valor en `modo_comns` | Sockets que puede abrir | `is_hub` (Fan-Out WAN → WAN) | Rol táctico real |
| :--- | :--- | :--- | :--- |
| **`RF`** | Solo `:5005` (Harris) | `false` | Estación o tropa únicamente en malla Harris ANW2C. |
| **`WAN`** | Solo `:5006` (Tailscale) | `false` | Teléfono SIMEDT o estación remota solo por Internet (apunta al Hub). |
| **`RF/WAN`** | Ambos (`:5005` + `:5006`) | `false` | **Pasarela táctica subordinada** (ej. `TLATOANI1`, `PAINANI1` o COT Móvil). Cruza tráfico RF ↔ WAN, pero **no** hace Fan-Out WAN → WAN. |
| **`WAN_HUB_1`** / **`WAN_HUB_2`** | Solo `:5006` (Tailscale) | `true` | **COT concentrador puro en Internet** (sin radio Harris). Recibe de nodos WAN y refleja (Fan-Out) a los nodos `ONLINE`. |
| **`RF/WAN_HUB_1`** / **`RF/WAN_HUB_2`** | Ambos (`:5005` + `:5006`) | `true` | **COT con radio Harris + concentrador WAN simultáneo** (ej. COT Móvil autónomo o laptop con Harris + Tailscale). |

---

## 3. Progresión del Empaquetado de `NodeStatusFlag` (`Heartbeat`)

| Etapa | Implementación en `NodeHeartbeat.status_code` (bitmask `int32`) |
| :--- | :--- |
| **Fase 0** | Se congela `enum NodeStatusFlag` en `itzamnaMessages.proto` (retrocompatible con `status_code = 1`). |
| **Fase 1 (ITZAMNÁ) y Fase 2 (SIMEDT)** | Helper dinámico base (`NODE_STATUS_ONLINE \| NODE_STATUS_RF`, más `NODE_STATUS_BFT_TX` en SIMEDT) y tabla en RAM `ActiveNodeState`. |
| **Fase 3 (ITZAMNÁ) y Fase 4 (SIMEDT)** | Se suman `NODE_STATUS_WAN` (`:5006` activo) y `NODE_STATUS_WAN_HUB` (`is_hub == true`), activando visualización **NetSA**. |
| **Fase 5 (Ambos)** | Se agrega `NODE_STATUS_GATEWAY` con pasarela `RF + WAN` activa y alerta visual ante doble pasarela en la misma malla. |

---

## 4. Comandos de Control de Sesión

* **Iniciar fase:** `iniciamos fase N`
* **Detener por límite de tokens:** `PAUSA POR LÍMITE`
* **Retomar en sesión nueva:** `REANUDAR POST PAUSA`