# Estado de Fases — SIMEDT / SICOTAM v2.0.0 (Windows / .NET MAUI)

Checkpoint local del repositorio **SIMEDT** para continuidad entre sesiones y coordinación con **ITZAMNÁ (Ubuntu)**.

---

## Estado Actual
- **Rama integradora:** `simedt_v2.0.0`
- **Subrama de fase:** `simedt_v2.0.0_fase0` (operaciones Git pendientes de confirmación/ejecución por el operador)
- **Fase en curso:** Fase 0 (`proto-contrato-v2`) — **Completada en SIMEDT** (siguiente: Fase 2 `simedt-rf-core-fixes`)
- **Última compilación en Visual Studio:** Verificada (`Recompilar solución`: **1 correcto, 0 errores**) con `Protocol/itzamnaMessages.proto` (`Grpc.Tools`) y `Resources/Raw/plan_comns_v2_lab.csv` (`MauiAsset`)

---

## Resumen de Avance por Fase (SIMEDT)

| Fase | Nombre corto | Estado | Notas / Checkpoint |
| :--- | :--- | :--- | :--- |
| **Fase 0** | `proto-contrato-v2` | **Completada** | Contrato `Protocol/itzamnaMessages.proto` y `Resources/Raw/plan_comns_v2_lab.csv` validados en Visual Studio (`Recompilar solución`: 1 correcto, 0 errores). Pendiente staging quirúrgico, commit e integración en Git. |
| **Fase 2** | `simedt-rf-core-fixes` | Pendiente (Siguiente) | Desbloqueada en SIMEDT tras el cierre de Fase 0; lista para auditoría en modo solo lectura (`iniciamos fase 2`) en coordinación con Fase 1 de ITZAMNÁ. |
| **Fase 4** | `simedt-wan-cot-ux` | Pendiente | Depende de Fase 2 y Fase 3 (ITZAMNÁ WAN Hub). |
| **Fase 5** | `gateway-rf-wan-release` | Pendiente | Pasarela `RF + WAN`, ICD y `git tag v2.0.0`. |
| **Fase 6** | `tactical-edit-upsert` | Pendiente | Edición / Update táctico conservando `id_tactico`. |

---

## Siguiente Micro-Bloque Inmediato
1. Revisar estado de Git (`git status --short` y rama activa) y ejecutar staging quirúrgico / commit de **Fase 0** (`proto-contrato-v2`) e integración en `simedt_v2.0.0` bajo confirmación del operador.
2. Iniciar **Fase 2** (`simedt-rf-core-fixes`) en modo solo lectura (`iniciamos fase 2`) para auditar red RF (`:5005`), GPS en segundo plano, presencia (`40 s`), visualización táctica y carga de CSV de 9 columnas.