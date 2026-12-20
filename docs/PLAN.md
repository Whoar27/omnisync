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
Fase 2: el planificador (`OmniSync.Core/Sync`) está escrito y probado en memoria. Falta:
- El umbral de borrado masivo se evalúa en cada ronda; el ejecutor debe acumularlo por ciclo.
- Fase 3 hecha: escaneo, hash, base de datos y diario, probados en carpetas temporales. Los cortes se
  simularon cerrando la base a mitad de una operación; falta probar matando el proceso de verdad.
- Fase 4, en curso: el ejecutor y la recuperación al arrancar funcionan sobre carpetas reales con una
  nube simulada (3.000 combinaciones de cambios sin perder contenido). Falta conectarlo a Graph.

Fase 1, parcial (`tools/OmniSync.Spike`, 2026-12-20, una cuenta personal, permiso `Files.ReadWrite`):
comprobados el inicio de sesión, subida simple, QuickXorHash igual al de OneDrive, descarga idéntica,
borrado condicionado con `If-Match`, envío a la papelera y consulta de cambios sobre una subcarpeta
propia. Sin probar: carpeta compartida (falta una segunda cuenta), subida por fragmentos, paginación y
caducidad del cursor de cambios.

```powershell
dotnet run --project tools/OmniSync.Spike -- <ruta al .env>
```
