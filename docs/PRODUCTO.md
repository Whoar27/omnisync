# Producto

## Qué es
Una aplicación de escritorio que se instala en cada PC y se comporta como OneDrive: sincroniza en
segundo plano, en los dos sentidos, desde la bandeja del sistema. Varias personas comparten el
almacenamiento de una sola cuenta de OneDrive, cada una con su propio espacio.

## Primera versión
- Carpetas de Windows (Escritorio, Documentos, Imágenes, Música, Vídeos) marcadas por defecto.
  Cada persona puede dejar todas, algunas o ninguna.
- Agregar cualquier otra carpeta del PC.
- Las carpetas se quedan donde están; no se mueven.
- Todo se guarda completo en el PC.
- Estado visible: al día, sincronizando, en pausa, sin conexión, requiere atención (con el motivo).
- Pausar, reanudar y dejar de sincronizar. Dejar de sincronizar nunca borra archivos.
- Historial de actividad: qué se subió, bajó, borró o quedó en conflicto.
- Inicio con Windows y actualización automática.

## Después
- Descarga bajo demanda (archivos solo en la nube).
- Iconos de estado en el Explorador.
- Límite de ancho de banda y administración de espacio por persona.

## Organización en la nube
`OmniSync/<persona>/<carpeta>`. Si la misma persona usa dos PC y elige la misma carpeta, se
sincroniza entre ambos, previa confirmación. Dos carpetas distintas con el mismo nombre nunca se
mezclan en silencio: la app pide otro nombre.

## Como OneDrive
| Situación | Comportamiento |
|---|---|
| Cambias un archivo en el PC | Se sube |
| Cambia en la nube | Se descarga |
| Cambia en los dos lados | Se conservan ambos; uno lleva el nombre del equipo |
| Borras en el PC | Va a la papelera de OneDrive |
| Se borra en la nube | Va a la Papelera de reciclaje de Windows |
| Sin internet | Se acumula y se sincroniza al volver |
| Borrado de muchos archivos | Se detiene y pide confirmación |
