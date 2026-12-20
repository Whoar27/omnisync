---
name: verificar
description: Usar antes de dar por terminado cualquier cambio de código en OmniSync o antes de un commit.
---

# Verificar

1. `dotnet build OmniSync.slnx` sin errores ni advertencias.
2. `dotnet test OmniSync.slnx` con todo en verde.
3. Si cambió la interfaz, abre la app y compruébalo.
4. Actualiza `docs/` si cambió una regla, una decisión o la fase del plan.
5. Informa con exactitud qué se probó y qué no.
