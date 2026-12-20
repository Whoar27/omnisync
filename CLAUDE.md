# OmniSync: instrucciones de trabajo

Sincronizador para Windows en C# / .NET 10 / WPF. Responde y documenta en español;
identificadores del código en inglés.

## Prioridad
No perder información del usuario. Está por encima de velocidad, funciones y estética.
Antes de tocar cualquier cosa que lea, escriba, mueva o borre archivos (locales o remotos),
lee `docs/SINCRONIZACION.md` y usa la skill `motor-sync`.

## Forma de trabajar
- El dueño del proyecto delega las decisiones técnicas: decide, anótalo en `docs/DECISIONES.md` y sigue.
- Si pide solo una respuesta o revisión, no modifiques nada.
- Cambios pequeños, con pruebas. No declares terminado nada sin ejecutar la skill `verificar`.
- Lleva las tareas en `docs/TAREAS.md`. Cada tarea terminada y verificada se commitea por separado,
  sin esperar a que lo pidan. No hagas `push` sin permiso.
- Con la cuenta real, solo se toca `OmniSync/`. Nada fuera de ahí, nunca.
- Prueba la sincronización solo con carpetas y cuentas de prueba, nunca con datos reales.

## Estructura
- `src/OmniSync.Core`: reglas y decisiones puras. Sin disco, red, base de datos ni interfaz.
- `src/OmniSync.Infrastructure`: SQLite, sistema de archivos, Microsoft Graph, autenticación.
- `src/OmniSync.App`: WPF y bandeja del sistema.
- `tests/`: pruebas.

## Interfaz
Primero completa en modo claro. Nada de colores escritos en las pantallas: siempre recursos del tema
con `DynamicResource`, para añadir después el modo oscuro y el automático del sistema.
Las acciones de cada pantalla van en el pie de la ventana: la principal a la derecha.
