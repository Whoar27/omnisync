# Arquitectura

## Capas
`App (WPF)` → `Infrastructure` → `Core`. `Core` no depende de nadie.

- **Core:** modelos, comparación de tres vías, planificación y reglas de seguridad. Recibe fotos del
  estado local, remoto y base, y devuelve un plan. Se prueba sin disco ni red.
- **Infrastructure:** base de datos, escaneo y vigilancia de carpetas, hash, transferencias,
  autenticación y ejecución del plan.
- **App:** interfaz y bandeja. No decide nada sobre archivos.

## Flujo
1. Recoger cambios de la nube y del disco, y guardarlos.
2. `Core` genera el plan.
3. El ejecutor anota cada operación en el diario, revalida, actúa y confirma.

## Datos locales
SQLite en `%LOCALAPPDATA%\OmniSync\`, con `journal_mode=WAL`, `synchronous=FULL` y claves foráneas.
Tablas actuales: `base_item` (último estado sincronizado), `remote_node` y `remote_cursor` (la nube por
identificadores), `hash_cache` y `operation` (diario). El esquema lleva versión; al añadir la primera
migración habrá que copiar la base antes. La actividad reciente está en `activity` (esquema 2; antes de migrar se guarda una copia).
Las carpetas y ajustes van en `config.json`.

El escáner reutiliza el hash guardado si no cambiaron tamaño, fecha ni identificador. Un cambio que
conserve los tres pasaría desapercibido, así que **el ejecutor debe volver a calcular el hash antes de
reemplazar o borrar un archivo local**.

## Nube
- Cliente propio y delgado sobre `HttpClient` para Microsoft Graph, con una sola instancia reutilizada.
- Autenticación con MSAL: navegador del sistema con PKCE; caché de tokens cifrada con DPAPI.
- Los elementos se siguen por `driveId` + `itemId`, nunca por ruta. La consulta de cambios no
  devuelve rutas.
- Escrituras condicionadas con `If-Match`; archivos nuevos con `conflictBehavior=fail`.
- Borrado con `DELETE`, que envía a la papelera de OneDrive.
- Sesiones de subida reanudables, fragmentos secuenciales de 10 MiB (múltiplo de 320 KiB).
- Hash QuickXorHash por bloques, fuera del hilo de interfaz.

## Instalación
Velopack: instalación por usuario, sin administrador, con actualizaciones.
