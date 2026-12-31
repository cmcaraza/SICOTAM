# Reglas del Workspace — SIMEDT / SICOTAM (.NET MAUI / C#) — Migración v2.0.0

Este archivo define las reglas obligatorias de trabajo para el agente en el repositorio **SIMEDT** (Windows / Visual Studio / .NET MAUI / C# / SQLCipher), manteniendo sincronía estricta con **ITZAMNÁ** (Ubuntu / C++ Qt 5.15.2 / MySQL).

---

## 1. Protocolo Obligatorio: "Análisis y Debate Primero"

Antes de editar cualquier archivo, crear ramas o ejecutar comandos que modifiquen el estado del repositorio:
1. **Modo solo lectura primero:** Inspecciona los archivos reales en disco (`SICOTAM.csproj`, `Protocol/itzamnaMessages.proto`, servicios C#, vistas XAML y `docs/`).
2. **Impacto arquitectónico:** Expón claramente el impacto en **SIMEDT (C#/XAML)**, **SQLCipher / `catalogs.db`**, **Protocolo ITDL (wire)** y **compatibilidad con ITZAMNÁ**.
3. **Transparencia de datos crudos:** Reporta límites, timeouts (ej. `40 s` presencia, barrido `1 s`), umbrales, filtros y hallazgos exactos sin ocultar advertencias.
4. **Propuesta y autorización:** Presenta el plan en **micro-bloques de 1 a 3 archivos** y espera autorización explícita del operador antes de pasar a código (política *fail-closed*).

---

## 2. Entorno Tecnológico (.NET MAUI / Visual Studio / Android)

- **Proyecto principal:** `SICOTAM.csproj` (C# / .NET MAUI, despliegue objetivo en Android — Motorola G56).
- **Compilación y generación de Protobuf:**
  - `Protocol/itzamnaMessages.proto` debe permanecer **idéntico byte a byte** al congelado en ITZAMNÁ.
  - La regeneración de clases C# (`Itzamna.Itdl`) ocurre vía **`Grpc.Tools`** al compilar en Visual Studio (**Build → Rebuild Solution**). No edites manualmente archivos `.cs` autogenerados en `obj/`.
  - Propiedades obligatorias en Visual Studio:
    - `Protocol/itzamnaMessages.proto`: `Build Action = Protobuf`, `gRPC Stub Classes = None`.
    - `Resources/Raw/plan_comns_v2_lab.csv`: `Build Action = MauiAsset`.
- **CSV de comunicaciones:** Nunca sugieras abrir ni guardar los `.csv` en Excel (altera delimitadores `,` a `;`).
- **Compilación verificada:** Si el entorno aislado no puede invocar `dotnet build` / `MSBuild` con las cargas de trabajo de MAUI/Android, detente y solicita al operador ejecutar **Recompilar solución** en Visual Studio y reportar el resultado (`0 errores`).

---

## 3. Reglas de Base de Datos (SQLCipher y `catalogs.db`)

- **Base de misión (`mission_<Folio>.db` — SQLCipher):**
  - Mantén retrocompatibilidad con planes de 7 columnas (`v1.0.0`) y soporte completo para 9 columnas (`v2.0.0`: `ip_wan`, `modo_comns`).
  - Toda actualización táctica (Fase 6) debe ejecutarse como `UPSERT` conservando el `id_tactico` original (sin duplicar registros).
  - **Candado doctrinal:** Nunca permitir edición manual sobre `IsOwnUnit` ni sobre trazas amigas (`AMIGO` / `UNIDADPROPIA`).
- **Catálogos (`catalogs.db`):** Respeta la política de lectura/codificación vigente (Latin1 vs. UTF-8) sin introducir migraciones destructivas.
- **Cero escrituras por datagrama innecesarias:** El estado de presencia (`ActiveNodeState`) y caché de deduplicación (IV 12 B) se mantienen en RAM.

---

## 4. Control de Versiones (Git) y OPSEC

- **Estrategia de ramas:**
  - Rama integradora: `simedt_v2.0.0`.
  - Subramas por fase: `simedt_v2.0.0_fase0`, `simedt_v2.0.0_fase2`, `simedt_v2.0.0_fase4`, `simedt_v2.0.0_fase5`, `simedt_v2.0.0_fase6`.
- **Prohibido el staging masivo:** Nunca ejecutar `git add .`, `git add -A`, `git add --all` ni `git commit -a`.
- **Staging quirúrgico:** Agregar únicamente archivo por archivo (`git add <ruta/exacta>`) tras revisar `git status --short`.
- **Sin acciones irreversibles:** Prohibido ejecutar `git commit`, `git merge`, `git rebase` o `git push` sin confirmación explícita del operador.
- **OPSEC:** Nunca versionar credenciales reales, llaves operativas reales, dumps de bases de misión ni archivos binarios de compilación (`bin/`, `obj/`). Usar únicamente llaves ficticias de laboratorio en los CSV de prueba.

---

## 5. Documentación de Referencia y Comandos de Control

- Documentos maestros compartidos en `docs/`:
  - `docs/PLAN_V2_0_0.md`
  - `docs/PARAMETROS_OPERATIVOS_ITDL.md`
  - `docs/REFERENCIA_CONEXION_FASES_V2.md`
  - `docs/ESTADO_FASES.md` (checkpoint local de SIMEDT)
- **Comandos de sesión:**
  - `iniciamos fase N`: Auditar en modo solo lectura los archivos de la fase `N` y presentar propuesta.
  - `PAUSA POR LÍMITE`: Detener inmediatamente cualquier edición, actualizar `docs/ESTADO_FASES.md` con el punto exacto de pausa y entregar resumen de cierre.
  - `REANUDAR POST PAUSA`: Auditar `git status --short`, rama activa y `docs/ESTADO_FASES.md` antes de proponer el siguiente micro-bloque.