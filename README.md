# OmniSync

**Sincronización de carpetas de Windows con OneDrive para varias personas que comparten un mismo
almacenamiento.**

OmniSync se instala en cada PC y trabaja como OneDrive: en segundo plano, desde la bandeja del
sistema, manteniendo iguales tus carpetas y la nube. Su prioridad es no perder información.

> **En desarrollo.** Las funciones descritas abajo son las previstas; la aplicación todavía no
> sincroniza archivos.

## Qué hará
- Proteger Escritorio, Documentos, Imágenes, Música y Vídeos, marcadas por defecto. Puedes elegir
  todas, algunas o ninguna.
- Sincronizar cualquier otra carpeta del PC, sin moverla de su sitio.
- Subir y descargar los cambios en los dos sentidos.
- Dar a cada persona su propio espacio en la nube.
- Mostrar qué está al día, qué se está sincronizando y qué necesita tu atención.
- Actualizarse sola.

## Cómo cuida tus archivos
- Lo que se borra va a la papelera, de OneDrive o de Windows.
- Si un archivo cambia en dos sitios, se conservan las dos versiones.
- Un apagón o una cancelación no deben dejar archivos a medias.
- Ante un borrado masivo, se detiene y pide confirmación.

## Requisitos
- Windows 10 u 11 de 64 bits
- Una cuenta de Microsoft con OneDrive

## Para desarrolladores
Hecha en C# con .NET 10 y WPF. Para compilar y probar:

```powershell
dotnet build OmniSync.slnx
```
```powershell
dotnet test OmniSync.slnx
```

Más detalle: [producto](docs/PRODUCTO.md) · [sincronización segura](docs/SINCRONIZACION.md) ·
[arquitectura](docs/ARQUITECTURA.md) · [decisiones](docs/DECISIONES.md) · [plan](docs/PLAN.md) · [tareas](docs/TAREAS.md)

## Licencia y aviso
Uso sujeto a [LICENSE.txt](LICENSE.txt). OmniSync no es un producto de Microsoft ni está afiliado a
Microsoft. Mantén copias de seguridad independientes de tu información.

Desarrollado por [William Hoyos](https://williamhoyos.com).
