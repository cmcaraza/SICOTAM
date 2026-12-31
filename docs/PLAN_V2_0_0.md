# PLAN MAESTRO DE ARQUITECTURA, REGLAS Y FASES — ITZAMNÁ & SIMEDT `v2.0.0`

> **Propósito de este documento:** Servir como contrato técnico y doctrinal único para el desarrollo de `v2.0.0` en **ITZAMNÁ** (C++/Qt 5.15.2 + MySQL) y **SIMEDT** (C#/.NET MAUI Android). Ningún agente o desarrollador debe desviarse de las reglas inamovibles ni improvisar automatizaciones fuera de lo aquí especificado.

---

## 1. Reglas Inamovibles de Doctrina, Seguridad y Arquitectura

### 1.1 Doctrina de Mando (Human-in-the-Loop)
1. **Prohibido el failover automático de COT (`WAN_HUB`):** Para evitar escenarios de *split-brain* por microcortes de red, las terminales **NUNCA** cambiarán automáticamente de `COT PRINCIPAL` a `COT SECUNDARIO`.
2. **Detección automática, decisión humana:** El sistema detecta y alerta (visual + `LOG`) si el COT pierde latido (`> 20 s`) o si existen dos pasarelas `RF_WAN` simultáneas en la misma malla RF. El cambio de destino o rol lo ejecuta el operador tras recibir orden.
3. **Interfaz a prueba de estrés (1 toque, sin listas):** En el panel `ENLACE`, el cambio entre `COT PRINCIPAL` (`WAN_HUB_1`) y `COT SECUNDARIO` (`WAN_HUB_2`) se hace con **dos botones directos precargados desde el Plan CSV en RAM** (sin menús desplegables ni edición manual de IPs). Si no existe `WAN_HUB_2` en el CSV, el segundo botón permanece deshabilitado.

### 1.2 Aislamiento de Dominios, Criptografía y Fan-Out Eficiente
4. **Tres índices aislados en RAM (en ambos proyectos):** Prohibido mezclar IPs de RF y WAN en el mismo diccionario. `ItzamnaPlanComnsMemoryRegistry` (C++) e `InMemoryPlanComnsRegistry` (C#) deben mantener:
   * Mapa 1: Indexado por `ipHost` (consultado exclusivamente por Socket RF `:5005`).
   * Mapa 2: Indexado por `ipWan` (consultado exclusivamente por Socket WAN `:5006`).
   * Mapa 3: Indexado por `id_tactico` (32 bytes) para resolución O(1) de corresponsales, remitentes y listas Fan-Out.
5. **Criptografía y Anti-Bucle:** Se mantiene `PBKDF2-HMAC-SHA256` (`200,000` iteraciones) y `AES-256-GCM` (llave 32 B, IV 12 B, TAG 16 B, AAD 8 B). Todo reenvío (Fan-Out WAN o puente `RF ↔ WAN`) exige validación previa de TAG + AAD, *Split Horizon* y **caché de IV de 12 bytes (`10 s`)** en RAM.
6. **Fan-Out inteligente en COT Hub (ITZAMNÁ):**
   * Reenviar únicamente hacia las `ip_wan` de nodos **`ONLINE`** (que hayan emitido latido dentro del timeout activo, excluyendo `senderIp`), evitando tráfico muerto hacia nodos apagados.
   * **Prioridad en RAM antes de MySQL:** Al validar un datagrama en `:5006`, ejecutar primero el Fan-Out en RAM (microsegundos) y luego la persistencia en MySQL para no bloquear el socket ni la UI.
7. **Autoridad del Plan CSV vs. XML:** El Plan CSV (MySQL / RAM) es la única fuente de verdad criptográfica (`missionKey`, `id_tactico`, `ip_wan` autorizadas). El XML (`cmca_config.xml`) solo guarda parámetros locales de estación (`chmod 600` en Linux). La `ip_wan` local se autodetecta desde `tailscale0` / `tun0`, no se escribe fija en XML.

### 1.3 Integridad de Base de Datos y Cero Regresiones
8. **Harris NMEA intacto en hardware:** Jamás modificar el formato NMEA ni programar hashes en radios Harris. `SP_InsertUpdateHarrisPosition` sigue buscando en `radio_edt` por `TRIM(re.nombre_cpa) = TRIM(_rxName)`, pero valida existencia en `Track` por `WHERE t.id_tactico = _id_tactico_hash` y homologa `DinamictrackInformation.callsign = name_cpa`.
9. **No tocar funciones SQL heredadas de Harris:** `fn_checkHarrisConnStatus()` y su código C++ no se modifican.
10. **Aislamiento de servicios `ITDL` vs. `ITDL_WAN`:**
    * Crear servicio `ITDL_WAN` en `Conector_service`.
    * En `sp_hbeatConnectors`, usar búsqueda en **2 niveles**: primero igualdad exacta (`UPPER(TRIM(descripcion)) = UPPER(TRIM(_rxNameService)) LIMIT 1`); solo si devuelve `NULL`, respaldo heredado `LIKE CONCAT('%', _rxNameService, '%') LIMIT 1`.
    * Crear `fn_checkServiceConnStatus(p_conector, p_servicio, p_timeout_sec)` con `ORDER BY ultima_actualizacion DESC LIMIT 1`. Mantener `fn_checkITDLConnStatus()` como *wrapper* llamándola con `('ITDL', 'ITDL', 30)`.
11. **Cero escrituras a MySQL por datagrama:** En `ItzamnaDataLinkNetworkManager`, eliminar las llamadas a `setConnectorStatus` por paquete enviado/recibido. Sustituir por una bandera `m_hadTraffic` en RAM + un **`QTimer` cada 3 segundos** en todos los modos (`RF`, `WAN`, `RF_WAN`).
12. **Apagado limpio de Harris en Solo WAN:** Cuando ITZAMNÁ opere en modo `WAN`, no debe iniciar el decodificador Harris (`:10011`), debe omitir su watchdog en `UpdateConnStatusIndicators()` y mostrar `OFF (WAN)` en estilo neutral.

### 1.4 Cero Hardcodeo y Restricciones de Edición
13. **Constantes centralizadas:** Todos los umbrales, timeouts y límites operativos deben declararse en un único archivo de constantes por proyecto y documentarse en `./docs/PARAMETROS_OPERATIVOS_ITDL.md`.
14. **Candado doctrinal de edición (Fase 6):** La posición propia (`IsOwnUnit`) y todas las trazas amigas (`AMIGO` / `UNIDADPROPIA`) son **estrictamente no editables**. Solo son editables POIs, AOIs y trazas no amigas, conservando siempre su `id_tactico` original para `UPSERT`.

---

## 2. Contratos Técnicos Congelados (`v2.0.0`)

### 2.1 Protocolo `./itzamnaTacticalDataLink/proto/itzamnaMessages.proto` v2.0.0
* **Bitmask de estado (`NodeHeartbeat.status_code = 3`):**
  ```protobuf
  enum NodeStatusFlag {
      NODE_STATUS_UNKNOWN  = 0;
      NODE_STATUS_ONLINE   = 1;   // Bit 0 (0x01): Nodo operativo / QRU
      NODE_STATUS_RF       = 2;   // Bit 1 (0x02): Socket RF (ANW2C :5005) activo
      NODE_STATUS_WAN      = 4;   // Bit 2 (0x04): Socket WAN (Tailscale :5006) activo
      NODE_STATUS_GATEWAY  = 8;   // Bit 3 (0x08): Pasarela RF <-> WAN activa
      NODE_STATUS_WAN_HUB  = 16;  // Bit 4 (0x10): Concentrador Fan-Out WAN activo
      NODE_STATUS_BFT_TX   = 32;  // Bit 5 (0x20): Transmitiendo posicion propia (BFT ON)
  }
  ```
* **Trazabilidad de remitente:** Agregar `bytes id_tactico_remitente` al final de:
  * `TacticalTrack` → etiqueta `= 18`
  * `PointOfInterest` → etiqueta `= 9`
  * `AreaOfInterest` → etiqueta `= 11`

### 2.2 Plan CSV v2.0.0 (9 columnas, retrocompatible con 7)
`name_cpa,ip_radio,ip_host,rol,mision_key_global,p2p_key,folio_mision,ip_wan,modo_comns`
* Valores válidos de `modo_comns`: `RF`, `WAN`, `RF_WAN`, `WAN_HUB_1`, `WAN_HUB_2`, `RF/WAN_HUB_1`, `RF/WAN_HUB_2`.
* Nodos de laboratorio (en `./utilerias/`): COT Central `100.88.181.120` (`WAN_HUB_1`), Motorola G56 `100.78.206.110` (`WAN`).

### 2.3 Configuración XML en ITZAMNÁ (`cmca_config.xml`)
Dentro de `<ITDL>`, agregar:
```xml
<WAN mode="RF" port="5006" net_interface="tailscale0" cot_ip="100.88.181.120" is_hub="false"/>
```

---

## 3. Estrategia de Ramas Git

* **Rama integradora:** `itzamna_v2.0.0` (creada desde `itzamna_v1.0.0_QA`) y `simedt_v2.0.0`.
* **Subramas de trabajo por fase:** `itzamna_v2.0.0_fase0`, `itzamna_v2.0.0_fase1`, `itzamna_v2.0.0_fase3`, `itzamna_v2.0.0_fase5` (y equivalentes `simedt_v2.0.0_faseN`).
* **Regla:** Cada subrama nace siempre desde `itzamna_v2.0.0` (o `simedt_v2.0.0`). Tras aprobar la compuerta de salida de una fase, se fusiona de vuelta a la rama integradora antes de abrir la siguiente.

---

## 4. Plan de Ejecución por Fases y Compuertas

### Fase 0 — Resguardo Git, Documentación Viva y Contrato Binario (Compartido)
* Respaldo BD (`mysqldump --routines --triggers`) y creación de ramas integradoras `itzamna_v2.0.0` y `simedt_v2.0.0` + subrama `fase0`.
* Congelar `./itzamnaTacticalDataLink/proto/itzamnaMessages.proto` v2.0.0, regenerar con `protoc` (`3.12.4`) / `Grpc.Tools` y validar `./docs/PARAMETROS_OPERATIVOS_ITDL.md` + CSV de laboratorio (7 y 9 columnas en `./utilerias/`).
* **Compuerta:** Ambos proyectos compilan con 0 errores usando las nuevas clases Protobuf.

### Fase 1 — Bugs MySQL / C++ y Base `v2.0.0` en ITZAMNÁ (Modo RF intacto)
* **1A (SQL en `./SQLscripts/v2.0.0/` bajo revisión humana):** `radio_edt.ip_wan`, `plan_trans_mision_edt.modo_comns`, alta `ITDL_WAN`; fixes en `SP_InsertUpdateHarrisPosition`, `sp_InsertTrackITDL` (reparar `WHEN 3` Tierra + `height`, `callsign`, `modo1/2/3`), `sp_insertar_plan_transmisiones`, `sp_get_current_mission_plan`, `sp_hbeatConnectors` y `fn_checkServiceConnStatus`.
* **1B (C++/Qt 5.15.2):** Inicializar/detener `m_heartbeatTimer`; `qint64` en `broadcastDatagram`; `QTimer` 3 s + `m_hadTraffic`; limpiar `m_itdlNetwork` muerto, no reiniciar ITDL en `STANDBY` y corregir 3 bugs en `case false` de `c2cmcaprincipalwindow.cpp`; CSV 9 cols + 3 índices aislados en RAM + `<WAN>` en XML + `NodeStatusFlag` e `id_tactico_remitente`.
* **Compuerta:** ITZAMNÁ opera limpio en RF (`:5005`) sin Error 1242 ni fugas de timer.

### Fase 2 — Bugs Críticos y Base `v2.0.0` en SIMEDT (C# / Android)
* Archivo central de constantes; `FOREGROUND_SERVICE_LOCATION`; rutas completas sin tope `500`/`150` + *Douglas-Peucker*; GNSS unificado `<= 20 m`; flecha estable; filtro helicóptero `110 m/s`; `_onlineNodes` por `idTacticoHex` + timeout `40 s` en `Preferences` con barrido `1 s`; botón `VER HISTORIAL` en Chat; botón `BFT ON/OFF/BLOQ` en Ficha `MI POSICIÓN`; CSV 9 cols + 3 índices RAM + `NodeStatusFlag` + `id_tactico_remitente` + `SettingsPage` en caliente.
* **Compuerta RF:** Prueba cruzada **ITZAMNÁ ↔ SIMEDT v2.0.0** al 100 % en `:5005` + validación del factor de radio en AOIs (`metros` vs. `km`).

### Fase 3 — Modo Solo WAN y COT Hub en ITZAMNÁ (`100.88.181.120:5006`)
* Socket B Unicast `:5006` (`SO_RCVBUF` 4 MB, autodetección `tailscale0`), reporte `ITDL_WAN`, caché IV 12 B (`10 s`) y **Fan-Out `WAN → WAN` solo a nodos `ONLINE` ejecutado en RAM antes de MySQL** cuando `is_hub == true`.
* Apagado limpio de Harris en Solo WAN (`OFF (WAN)`), mini-interfaz de conmutación en caliente (`RF / WAN` + `Asumir WAN HUB`) e insignias NetSA en corresponsales.
* **Compuerta:** COT vivo en `100.88.181.120:5006` con `ITDL_WAN` activo y Harris en `OFF (WAN)`.

### Fase 4 — Modo Solo WAN, Tailscale y UX Rápida en SIMEDT (`100.78.206.110`)
* `AndroidWanNetworkMonitorService` (`TRANSPORT_VPN` sin `NET_CAPABILITY_NOT_VPN`) + `CONNECT_VPN` / botón respaldo "Abrir Tailscale".
* `UdpWanUnicastTransport` (`:5006`), selector `Solo RF / Solo WAN` (forzando GPS Interno y deteniendo `:10011` en Solo WAN) y **botón 1-toque `COT PRINCIPAL / COT SECUNDARIO`**.
* Barra de atajos rápidos en Chat (`CONFIRMO RX`, etc.), botón `CONFIRMAR RX` en Ficha Táctica, botón rápido **`POI`** en `MI POSICIÓN` (`<DISTINTIVO>_<yyMMdd_HHmmss>`, `"PRIORIDAD 1"`) e insignias NetSA.
* **Compuerta Solo WAN:** Prueba real Motorola G56 (`100.78.206.110`) ↔ COT (`100.88.181.120:5006`) + Fan-Out hacia un 2.º equipo WAN.

### Fase 5 — Pasarela Táctica `RF + WAN` y Cierre `v2.0.0` (Ambos)
* Operación simultánea `:5005` + `:5006`, puente `RF ↔ WAN` con *Split Horizon* + caché IV 12 B, emisión de `NODE_STATUS_GATEWAY` y alerta visual/LOG ante doble pasarela en la misma malla RF.
* Fusión a rama principal, etiquetas `git tag -a v2.0.0` y redacción del **ICD oficial ITDL v2.0.0**.

### Fase 6 — Edición Táctica en Campo (SIMEDT — Prioridad Baja)
* Botón `EDITAR` en Ficha Táctica únicamente para POIs, AOIs y trazas no amigas, conservando `id_tactico` para `UPSERT` local/MySQL y retransmisión ITDL. Candado estricto: `IsOwnUnit` y trazas amigas no editables.

---

## 5. Protocolo de Trabajo para el Agente en Antigravity

1. **Una fase (o subfase) por turno:** Nunca ejecutar múltiples fases en una sola corrida.
2. **Plan antes de editar:** Listar siempre los archivos a modificar antes de escribir cambios y esperar aprobación.
3. **SQL bajo revisión humana:** Generar todos los cambios de MySQL como scripts numerados en `./SQLscripts/v2.0.0/`; nunca ejecutar `DROP`/`ALTER` directo contra BD.
4. **Git explícito y compilación por compuerta:** Prohibido `git add .`; verificar compilación limpia en Qt 5.15.2 o .NET MAUI y detenerse antes de `git commit`.