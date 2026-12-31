---
name: flujo-itdl-v2
description: Flujo estructurado para ejecutar la migración ITDL v2.0.0 en SIMEDT (.NET MAUI / C# / Visual Studio / SQLCipher) en fases y micro-bloques sincronizados con ITZAMNÁ.
---

# Skill: Flujo ITDL v2.0.0 (SIMEDT — Windows / .NET MAUI)

Aplica este flujo cada vez que el operador inicie o retome una fase de la migración `v2.0.0` en **SIMEDT**.

## Fases Aplicables en SIMEDT

| Fase | Subrama | Nombre corto commit | Objetivo principal |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `simedt_v2.0.0_fase0` | `proto-contrato-v2` | Sincronizar `Protocol/itzamnaMessages.proto` y `Resources/Raw/plan_comns_v2_lab.csv`, validar `Grpc.Tools` y compilar en 0 errores. |
| **Fase 2** | `simedt_v2.0.0_fase2` | `simedt-rf-core-fixes` | Fixes críticos RF (`:5005`), GPS background, ruta completa, timeout `40 s`, flecha/icono, ficha BFT, CSV/RAM 9 columnas, `NodeStatusFlag` base y ajustes en caliente. |
| **Fase 4** | `simedt_v2.0.0_fase4` | `simedt-wan-cot-ux` | Modo Solo WAN en Tailscale (`:5006`), selector 1-toque `COT PRINCIPAL` / `COT SECUNDARIO`, atajos de chat (`CONFIRMO RX`), botón **POI** rápido (`PRIORIDAD 1`, `DISTINTIVO_yyMMdd_HHmmss` UTC). |
| **Fase 5** | `simedt_v2.0.0_fase5` | `gateway-rf-wan-release` | Pasarela `RF + WAN` (*Split Horizon*, caché IV 12 B, bit `GATEWAY`, alerta doble pasarela), cierre del ICD y `git tag v2.0.0`. |
| **Fase 6** | `simedt_v2.0.0_fase6` | `tactical-edit-upsert` | Edición / Update táctico de POIs, AOIs y trazas no amigas conservando `id_tactico` (bloqueo estricto a `IsOwnUnit` y trazas amigas). |

*(Las Fases 1 y 3 se ejecutan en ITZAMNÁ/Ubuntu; aquí solo se consultan como referencia de compatibilidad.)*

## Procedimiento Obligatorio por Fase

### Paso 1: Auditoría en Modo Solo Lectura
1. Lee `docs/PLAN_V2_0_0.md`, `docs/PARAMETROS_OPERATIVOS_ITDL.md`, `docs/REFERENCIA_CONEXION_FASES_V2.md` y `docs/ESTADO_FASES.md`.
2. Verifica la rama actual y `git status --short`.
3. Inspecciona los archivos C#/XAML/`.csproj`/`.proto` directamente involucrados en la fase solicitada.
4. **No edites archivos ni crees ramas todavía.**

### Paso 2: Propuesta de Micro-Bloques y Debate
Presenta al operador:
1. Diagnóstico del estado actual en disco.
2. Impacto en SIMEDT, SQLCipher, red (RF `:5005` / WAN `:5006`) e interoperabilidad con ITZAMNÁ.
3. Desglose en **micro-bloques de 1 a 3 archivos** con los cambios exactos.
4. Preguntas puntuales de confirmación antes de solicitar autorización.

### Paso 3: Ejecución Quirúrgica y Verificación
Tras recibir autorización explícita:
1. Trabaja sobre la subrama `simedt_v2.0.0_faseN` (creada desde `simedt_v2.0.0`).
2. Aplica únicamente el micro-bloque aprobado.
3. Solicita al operador ejecutar **Compilar → Recompilar solución** en Visual Studio (o verifica compilación si el entorno lo permite) hasta obtener **0 errores**.
4. Actualiza `docs/ESTADO_FASES.md` con los archivos tocados, el resultado de compilación y el siguiente paso.
5. **Detente antes de hacer `git commit` o `git push`** y entrega la lista exacta de archivos para staging manual.

## Protocolo de Pausa y Reanudación
- Ante **`PAUSA POR LÍMITE`**: detén cualquier edición en curso, guarda el estado exacto en `docs/ESTADO_FASES.md` y reporta qué micro-bloque quedó pendiente.
- Ante **`REANUDAR POST PAUSA`**: lee `docs/ESTADO_FASES.md`, verifica `git status --short` y rama activa, y presenta el siguiente micro-bloque para aprobación.