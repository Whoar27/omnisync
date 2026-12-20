# Tareas

Cada tarea terminada y verificada se cierra con su propio commit, que incluye la actualización de
este archivo. Las tareas nuevas se anotan aquí en cuanto aparecen.

## En curso
Ninguna.

## Pendientes
- [ ] Reanudar una subida grande después de cerrar el programa (hoy empieza de nuevo).

- [ ] Prueba de carpeta compartida entre dos cuentas. **Requiere una segunda cuenta.**
- [ ] Probar la interfaz completa con una cuenta y carpetas de prueba.
- [ ] Porcentaje de avance en archivos grandes y abrir un archivo desde la actividad.
- [ ] Estado de sincronización de cada archivo en la sección Archivos.
- [ ] Instalador y actualizaciones con Velopack. Ojo: instala en `%LOCALAPPDATA%\<id>`; el id no puede
      coincidir con la carpeta de datos `%LOCALAPPDATA%\OmniSync`, o desinstalar borraría la base.
- [ ] Modo oscuro y modo automático según Windows (después de completar la interfaz en claro).

## Terminadas
- [x] Instalar el SDK de .NET 10 y Visual Studio Community.
- [x] Crear la solución, la documentación y las reglas de sincronización.
- [x] Planificador de tres vías y QuickXorHash, con pruebas.
- [x] Prueba con una cuenta real dentro de `OmniSync/pruebas`.
- [x] Escaneo de carpetas, base de datos y diario de operaciones.
- [x] Inicio de sesión de Microsoft para la aplicación.
- [x] Carpetas por usuario (`OmniSync/<usuario>/<carpeta>`) y motor para varias carpetas.
- [x] Interfaz en modo claro: inicio de sesión, persona, carpetas, estado y bandeja.
- [x] Resultado de cada sincronización, actividad reciente, panel junto al reloj y avisos.
- [x] Icono propio (se regenera con `tools/make-icon.ps1`).
- [x] Prueba que mata el proceso a mitad de una descarga y de una subida.
- [x] Secciones con barra lateral: Estado, Carpetas, Archivos, Actividad, Papelera y Configuración.
- [x] Opción de abrir al iniciar Windows (falta comprobarla reiniciando).
- [x] Vigilancia de las carpetas: sincroniza a los pocos segundos de un cambio.
- [x] Barra de almacenamiento con aviso desde el 70 % (rojo desde el 90 %).
- [x] Actividad unida a Estado: eran casi lo mismo.
- [x] Papelera desactivada o sin sitio: se comprueba antes y no se borra (probado simulando los ajustes).
- [x] Cliente de Microsoft Graph y subida por fragmentos, probados con la cuenta real en `OmniSync/pruebas`.
- [x] Ejecutor del plan y recuperación al arrancar, probados con una nube simulada.
- [x] Umbral de borrado masivo acumulado por ciclo y guardado en la base.
