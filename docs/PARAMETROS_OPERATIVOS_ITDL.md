# PARÁMETROS OPERATIVOS CRUDOS — ECOSISTEMA ITDL `v2.0.0` (ITZAMNÁ & SIMEDT)

> **Propósito:** Fuente única de verdad de todos los umbrales, timeouts, puertos, filtros y límites de visualización vigentes en `v2.0.0`. Todo valor en código (C++ y C#) debe declararse en el archivo central de constantes de cada proyecto y coincidir exactamente con esta tabla. Este documento es la semilla directa del **ICD oficial ITDL v2.0.0**.

---

## 1. Red, Puertos, Transporte y Presencia

| Parámetro | Valor `v2.0.0` | Rango / Validación | Aplica en | Notas operativas |
| :--- | :--- | :--- | :--- | :--- |
| **Multicast RF por defecto** | `239.168.20.2` | IPv4 Multicast | Ambos | Malla ANW2C / LAN táctica |
| **Puerto Socket A (RF)** | `5005` (UDP) | `1024–65535` | Ambos | Tráfico táctico RF |
| **Puerto Socket B (WAN)** | `5006` (UDP) | `1024–65535` | Ambos | Unicast sobre Tailscale (`100.x.y.z`), validar no colisión |
| **Puerto Harris NMEA** | `10011` (UDP) | `1024–65535` | Ambos | Desactivado automáticamente en modo Solo WAN |
| **Buffer RX Socket WAN (`SO_RCVBUF`)** | `4 MB` (`4194304 B`) | — | ITZAMNÁ (COT) | Absorbe ráfagas de entrada en modo Hub |
| **TTL Multicast RF** | `128` (ITZAMNÁ) / `32` (SIMEDT) | `1–255` | Ambos | Configurable en `SettingsPage` (SIMEDT) |
| **Intervalo Heartbeat (`NodeHeartbeat`)** | `1000 ms` (RF) / `3000–5000 ms` (WAN > 50 nodos) | `250–60000 ms` | Ambos | Ajustable en caliente |
| **Timeout presencia `ONLINE → OFFLINE`** | **`40 s`** (fábrica) | `5–300 s`, **siempre `>= 3 × Heartbeat`** | Ambos | Persistido en `Preferences` (SIMEDT) y `cmca_config.xml` (ITZAMNÁ) |
| **Cadencia de verificación `ONLINE → OFFLINE`** | **`1 s`** (Diseño A: barrido único en RAM) | Fijo | SIMEDT | Expiración exacta al cumplir el timeout configurado |
| **Alerta pérdida de latido COT (WAN)** | `> 20 s` | Fijo | SIMEDT | Alerta visual + `LOG` (sin failover automático) |
| **Reintento de socket ITDL tras error** | `3 s` (`3000 ms`) | Fijo | ITZAMNÁ | Recuperación automática de enlace |

---

## 2. Criptografía, Marco Binario y Anti-Bucle

| Parámetro | Valor `v2.0.0` | Aplica en | Notas operativas |
| :--- | :--- | :--- | :--- |
| **Derivación de llave (KDF)** | `PBKDF2-HMAC-SHA256`, **`200,000`** iteraciones (`32 B`) | Ambos | Derivado desde `missionKey` del Plan CSV |
| **Cifrado autenticado** | `AES-256-GCM` | Ambos | Llave `32 B`, IV `12 B`, TAG `16 B`, AAD `8 B` |
| **Tamaño mínimo de trama ITDL** | `39 B` (`JRC...PZT` + cabecera + IV + TAG) | Ambos | Descarte inmediato de tramas malformadas |
| **Caché anti-bucle de IV** | IV de **`12 B`**, vigencia **`10 s`** en RAM | Ambos | Obligatorio en Fan-Out WAN y Pasarela `RF ↔ WAN` |
| **Criterio de Fan-Out WAN (COT Hub)** | Solo hacia `ip_wan` de nodos **`ONLINE`** (excluye `senderIp`) | ITZAMNÁ | Ejecutado en RAM antes de insertar en MySQL |

---

## 3. GNSS, Filtrado de Movimiento, BFT y Segundo Plano (SIMEDT)

| Parámetro | Valor `v2.0.0` | Notas operativas |
| :--- | :--- | :--- |
| **Muestreo hardware GNSS** | `1 s` / `0 m` | Fuente principal para BFT y ruta |
| **Muestreo respaldo Red celular/Wi-Fi** | `2 s` | Nunca se usa para transmitir BFT (OPSEC) |
| **Prioridad GNSS sobre Red** | `10 s` | Ignora fixes de Red si hubo GNSS válido en los últimos `10 s` |
| **Antigüedad máxima de fix** | `15 s` | Medida por reloj monotónico del dispositivo |
| **Precisión GNSS unificada (Pantalla y BD)** | **`<= 20 m`** | Mismo umbral para pintar flecha y grabar en SQLCipher |
| **Precisión máxima respaldo Red** | `<= 20 m` | Solo referencia visual local |
| **Paso mínimo dinámico al guardar ruta** | `max(5 m, precisión × 0.5)` | Evita nube de puntos estando detenido |
| **Zona muerta visual de flecha (detenido)** | `vel < 0.8 m/s` y `dist < max(3 m, error × 0.5)` | Elimina temblor visual en pantalla |
| **Congelamiento de rumbo (flecha)** | `vel < 1.5 m/s` (~5.4 km/h) | Conserva el último rumbo válido estando quieto o lento |
| **Filtro anti-rebote (helicóptero + tierra)** | Techo **`110 m/s`** (~396 km/h), agnóstico al rol | Confirmación por continuidad: `<= max(35 m, vel × dt × 1.5)` |
| **Transmisión BFT en movimiento** | Cada **`5 s`** con avance `>= 5 m` | Solo con señal `GNSS`; arranca en `OFF` por OPSEC |
| **Transmisión BFT estacionario** | Cada **`30 s`** | Mantiene presencia posicional sin saturar enlace |
| **Alerta pérdida de señal BFT** | **`20 s`** sin fix válido | Píldora roja + contador en interfaz |
| **Resumen BFT en consola `LOG`** | Cada **`60 s`** | Evita saturación de bitácora |
| **Servicio en segundo plano Android** | `ItdlForegroundService`: `connectedDevice \| location` | Requiere `FOREGROUND_SERVICE_LOCATION` y permiso "Permitir todo el tiempo" |
| **Caché de altitud Harris NMEA (`$GPGGA`)** | `15 s` | Inyectada a `$GPRMC`; log de IPs rechazadas máx. 1 cada `15 s` |

---

## 4. Persistencia, Visualización, Chat y Objetos Tácticos (SIMEDT)

| Parámetro | Valor `v2.0.0` | Notas operativas |
| :--- | :--- | :--- |
| **Ruta propia (`tracks_history`, `IsLocal`)** | Guarda **TODO**; muestra **recorrido completo de misión** | Sin tope de `500` puntos; simplificación *Douglas-Peucker* en memoria |
| **Estela remota (`tracks_history`)** | Guarda **TODO** (throttle 1 reg / **`5 s`** por `id_tactico`); muestra **recorrido completo** | Sin tope de `150` puntos; simplificación *Douglas-Peucker* en memoria |
| **Chat táctico (`chat_messages`)** | Guarda **TODO** (UUID `16 B`); carga inicial **`15`** mensajes | Botón `VER HISTORIAL` oculto si total `<= 15`; carga bloques de **`30`** |
| **Botón rápido `POI` en `MI POSICIÓN`** | Nombre `<DISTINTIVO>_<yyMMdd_HHmmss>` (UTC, máx. **`50`** chars) | Clase doctrinal por defecto exacta: **`"PRIORIDAD 1"`** (ID `1`) |
| **Límites de texto TX (paridad MySQL)** | `poi_name`: `50`, `callSign_Track`: `150`, descripciones: `250` | Truncamiento preventivo antes de serializar Protobuf |
| **Geometría de AOI `CÍRCULO`** | **`48`** segmentos; radio por defecto `500 m` si llega `<= 0` | Factor de radio (`1.0` = metros) a validar en compuerta RF Fase 2 |

---

## 5. Temporizadores y Watchdogs de ITZAMNÁ (C++ y MySQL)

| Parámetro | Valor `v2.0.0` | Notas operativas |
| :--- | :--- | :--- |
| **Reporte de conectores a MySQL (`m_hadTraffic`)** | `QTimer` cada **`3 s`** | Aplica a `ITDL` y `ITDL_WAN`; cero escrituras por paquete |
| **Timeout conector `ITDL` / `ITDL_WAN` (SQL)** | **`> 30 s`** → `INACTIVO` | Evaluado por `fn_checkServiceConnStatus` (`fn_checkITDLConnStatus` como *wrapper*) |
| **Timeout conector `HARRIS` (SQL)** | **`> 15 s`** → `INACTIVO` | `fn_checkHarrisConnStatus()` permanece **intacta** |
| **Monitor UI de conectores (`UpdateConnStatusIndicators`)** | Cada **`5 s`** | Omite Harris y muestra `OFF (WAN)` en modo Solo WAN |
| **Refresco posición propia en barra inferior** | Cada **`3 s`** | — |
| **Chat HUD (`cmca_config.xml`)** | `hud_max_display="15"`, `db_max_messages="15"`, `db_max_time_sec="60"` | Paridad con carga inicial de SIMEDT |
| **Video ISR (LibVLC)** | Enganche `10 s`, pérdida/congelamiento `5 s`, grabación máx. `90 s` | — |