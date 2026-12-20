# Plan

| Fase | Contenido | Termina cuando |
|---|---|---|
| 0 | Esqueleto, documentación y reglas | Compila y las pruebas pasan |
| 1 | Prueba técnica: inicio de sesión y carpeta compartida entre dos cuentas de prueba | Se decide cómo entran varias personas |
| 2 | Núcleo: comparación de tres vías y protecciones | Cada fila de las tablas tiene prueba |
| 3 | Base de datos, escaneo, hash y diario | Sobrevive a cortes simulados |
| 4 | Subida y descarga con Graph | Sincroniza carpetas de prueba sin pérdidas |
| 5 | Interfaz, bandeja y asistente inicial | Se usa sin consola |
| 6 | Instalador, actualizaciones y pruebas largas en dos PC | Semanas de uso con copias, sin incidentes |

## Lo que se necesita del dueño
- Fase 1: el Client ID de la aplicación registrada en Microsoft (o registrar una nueva) y dos cuentas
  de prueba.

## Estado
Fase 2 hecha: el planificador (`OmniSync.Core/Sync`) está escrito y probado. El umbral de borrado
masivo cuenta todo el ciclo, no solo una ronda.

- Fase 3 hecha: escaneo, hash, base de datos y diario, probados en carpetas temporales. Los cortes se
  simularon cerrando la base a mitad de una operación; falta probar matando el proceso de verdad.
- Fase 4, casi completa: ejecutor, recuperación y cliente de Graph. El 2026-12-20 dos carpetas
  sincronizaron entre sí a través de la cuenta real, dentro de `OmniSync/pruebas`: subidas y descargas
  (con un archivo de 25 MB por fragmentos y uno vacío), conflicto, renombrado, borrado, rechazo por
  versión antigua y archivo sacado de la carpeta. Solo simulados: paginación, cursor caducado, límite
  de peticiones y reanudación de una subida. Matar el proceso a mitad de una transferencia está probado.

Interfaz: primera versión en modo claro (2026-12-20). Arranca y sus pantallas se revisaron con datos de
ejemplo; el recorrido completo con una cuenta aún no se ha probado.

Para ejecutarla hace falta `src/OmniSync.App/omnisync.json` (ver `omnisync.example.json`):

```powershell
dotnet run --project src/OmniSync.App
```

Sin probar de la fase 1: carpeta compartida (falta una segunda cuenta).

```powershell
dotnet run --project tools/OmniSync.Spike -- <ruta al .env>
dotnet run --project tools/OmniSync.Spike -- --sincronizar <ruta al .env>
```
