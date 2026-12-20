---
name: motor-sync
description: Usar antes de diseñar, cambiar o revisar código de OmniSync que lea, escriba, mueva, borre, compare o transfiera archivos, locales o en OneDrive.
---

# Cambios en el motor de sincronización

1. Lee `docs/SINCRONIZACION.md`.
2. Di qué regla y qué escenario toca el cambio. Si es un escenario nuevo, agrégalo a la tabla.
3. Escribe primero la prueba que falla. La decisión va en `Core`; la ejecución en `Infrastructure`.
4. Responde antes de terminar:
   - ¿Qué pasa si se corta la luz en cada paso?
   - ¿Repetir la operación causa daño?
   - ¿Qué pasa si el archivo cambió desde que se planificó?
   - ¿Un error de lectura puede interpretarse como borrado?
   - ¿Hay alguna forma de que se pierda la única copia?
5. Si la última respuesta es "sí" o "no lo sé", el cambio no está listo.
6. Ejecuta la skill `verificar`.
