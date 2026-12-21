# Tareas

Cada tarea terminada y verificada se cierra con su propio commit, que incluye la actualización de
este archivo. Las tareas nuevas se anotan aquí en cuanto aparecen.

## En curso
Ninguna.

## Pendientes

- [x] Papelera propia en la nube (decisión 34), «borrar definitivamente», caducidad a 30 días y políticas en Configuración.
- [x] La lista de la Papelera sale de la nube y se ve igual en todos los equipos de la persona.
- [x] Opción `--perfil` para abrir dos instancias de prueba con datos separados.
- [x] Carpetas compartidas entre personas de la misma cuenta (decisión 36).
- [x] Entrada «OmniSync» en el panel del Explorador con accesos directos (decisión 37).
- [x] El instalador quita la entrada del Explorador y los accesos directos al desinstalar (decisión 38).
- [x] Prueba de dos equipos con la misma cuenta (dos perfiles).
- [ ] Probar el instalador: instalar, abrir, actualizar y desinstalar en un PC limpio. Firmarlo cuando haya certificado.
- [ ] Prueba en un segundo PC con Windows (idealmente limpio) antes de entregar.
- [x] Probar la interfaz completa con una cuenta y carpetas de prueba.
- [x] Instalador y actualizaciones con Velopack: `tools\empaquetar.ps1` (decisión 38).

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
- [x] Una subida grande interrumpida continúa donde iba, si el archivo no cambió.
- [x] Porcentaje en archivos grandes y abrir un archivo desde la actividad.
- [x] Estado de sincronización de cada archivo en la sección Archivos.
- [x] Modo oscuro y automático según Windows, elegible en Configuración.
- [x] Una descarga interrumpida continúa donde iba y se comprueba el archivo entero.
- [x] El archivo que se transfiere sale en la lista, con su barra de avance.
- [x] Contador «N de Y» en la transferencia en curso; al reanudar muestra enseguida por dónde va.
- [x] Panel junto al reloj con encabezado, símbolo de estado y menú del engranaje.
- [x] Se cancelan las subidas abandonadas (renombrar a medias daba error 409).
- [x] Las acciones del panel van en el menú del engranaje, que se abre hacia dentro.
- [x] Comprobar contra OneDrive la restauración sobre un nombre ocupado: conserva los dos (OneDrive renombra al actual y la app le devuelve su nombre).
- [x] Mientras un archivo se sube queda bloqueado a propósito (abierto en solo lectura): no se puede modificar ni borrar hasta que termina, para no corromperlo. No hay nada que construir.
- [x] Barras de desplazamiento finas; tabla de Archivos con encabezado fijo y borrar a la Papelera.
- [x] Restaurar desde la Papelera de la app (comprobado contra OneDrive en `OmniSync/pruebas`).
- [x] Papelera por carpetas, confirmación al restaurar y nombres repetidos sin reemplazar.
- [x] Restaurar desde la copia del equipo, motivo de los fallos y confirmación al salir.
- [x] Vaciar la Papelera de la app (sin vaciar las de Windows ni OneDrive).
- [x] Casillas y selector de apariencia con los colores del tema.
- [x] Cliente de Microsoft Graph y subida por fragmentos, probados con la cuenta real en `OmniSync/pruebas`.
- [x] Ejecutor del plan y recuperación al arrancar, probados con una nube simulada.
- [x] Umbral de borrado masivo acumulado por ciclo y guardado en la base.
- [x] Contraseña por persona (candado en `.omnisync-acceso`), creación obligatoria y cambio desde Configuración; archivo comprobado contra OneDrive en `OmniSync/pruebas`.
- [x] Cerrar sesión borra la configuración de la cuenta; el correo ya no se muestra.
- [x] Marco común de pantallas (`PageFrame`), actividad de la última hora con historial, opción de abrir en la bandeja.
- [x] «Vaciar papelera» se detiene si la cuenta no ofrece el borrado definitivo (decisión 33).
