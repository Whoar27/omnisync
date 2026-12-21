# Decisiones

Fecha inicial: 2026-12-20.

| # | Decisión | Motivo | Descartado |
|---|---|---|---|
| 1 | C# con .NET 10 (soporte largo) | Rendimiento e integración con Windows y Microsoft | Python, Rust, Go, C++ |
| 2 | WPF | Maduro y suficiente para una app de bandeja | WinUI 3, Avalonia |
| 3 | SQLite | Transaccional, resiste apagones, un solo archivo, sin servidor | Archivos JSON, LiteDB, RocksDB, un servidor de base de datos |
| 4 | Núcleo puro separado | Permite probar todos los escenarios sin red ni disco | Lógica mezclada con la interfaz |
| 5 | Comparación de tres vías | Detecta cambios aunque la app estuviera cerrada | Confiar en avisos y fechas |
| 6 | Papeleras nativas de OneDrive y Windows | Menos código propio capaz de perder datos | Carpeta `.trash` propia |
| 7 | Cliente propio sobre Graph, MSAL para iniciar sesión | Control de reintentos y condiciones | SDK completo de Graph |
| 8 | Velopack | Actualiza solo y no pide administrador | Inno Setup, MSIX, ClickOnce |

| 9 | El plan es una ronda: lo que depende de otra operación espera a la siguiente | Evita reglas cruzadas difíciles de probar | Un plan único con todas las dependencias |

## Pendiente de una prueba técnica: cómo entran varias personas
**Preferida:** cada persona con su cuenta y una carpeta que el dueño le comparte. Da privacidad y
permite quitar el acceso.

Riesgos sin verificar: `sharedWithMe` está retirada; habría que llegar a la carpeta mediante un
acceso directo agregado a "Mis archivos"; no está documentado que la consulta de cambios funcione en
una carpeta compartida entre cuentas personales; probablemente exija `Files.ReadWrite.All`.

**Alternativa si falla:** todos con la misma cuenta. Es simple, pero **no hay privacidad**: cualquiera
puede ver y borrar lo de los demás. Antes de adoptarla hay que informar al dueño.

10. **La versión local reemplazada va a la Papelera de Windows.** Aunque OneDrive guarde historial,
    la regla 1 no admite excepciones. Sin papelera disponible, se queda como copia `-anterior`.
11. **Cursor caducado: se olvida el estado base.** Al no saber qué se borró, se copia lo que falte en
    cada lado y lo distinto se conserva dos veces. Puede reaparecer algo borrado; nunca se pierde.
12. **Interfaz primero en modo claro** (pedido del dueño). Se termina completa en claro, con los colores
    como recursos con nombre de función y `DynamicResource`, para añadir después el modo oscuro y el
    automático del sistema sin tocar las pantallas.
13. **Cada carpeta es un par independiente** con un identificador nuevo en cada alta. Quitarla no borra
    nada; volver a añadirla empieza sin historia. No se admiten carpetas solapadas ni del sistema.
    Dos equipos de la misma persona con carpetas del mismo nombre comparten la carpeta en la nube.
14. **Los avisos de cambios solo adelantan la sincronización.** Tras 3 segundos de calma se lanza un
    ciclo normal; la revisión de cada minuto se mantiene. Lo que se sincroniza sale siempre de
    escanear, así que un aviso perdido no pierde nada.
15. **Archivos y Papelera solo muestran.** Archivos recorre las copias locales sin modificarlas.
    Papelera lista los borrados sincronizados y abre la de Windows o OneDrive en la web para
    recuperar: restaurar desde la app no está implementado.
16. **Arranque con Windows desactivado por defecto**, y solo para el usuario actual.
17. **La actividad vive en Estado**, sin sección propia: mostraban casi lo mismo. El almacenamiento
    avisa desde el 70 % y en rojo desde el 90 %.
18. **La sesión de subida se guarda en la base** (es una dirección temporal que solo permite subir ese
    archivo) y se reanuda únicamente con el mismo contenido, destino y versión reemplazada.
19. **Apariencia «Como Windows» por defecto**, con claro y oscuro a elegir. El menú del icono junto al
    reloj y los cuadros de confirmación usan el aspecto de Windows.
20. **El temporal de una descarga se nombra por el contenido esperado** y se conserva al
    interrumpirse. Se borra si cambia la versión, si está mal o, sin nada pendiente, al abrir la app.
21. **El panel junto al reloj no tiene pie** (pedido del dueño): sus acciones van en el engranaje.
22. **Sin enlaces a OneDrive en la web** (los usuarios no tienen acceso). Reemplaza en parte la 15:
    Archivos ya permite borrar, siempre a la Papelera de Windows, y el motor lo propaga.
23. **Restaurar saca el elemento de la papelera de OneDrive** y el ciclo normal lo descarga. No se toca
    la Papelera de Windows. Lo borrado antes de la versión 4 de la base no tiene botón.
24. **La Papelera conserva las carpetas** y se restaura a la ubicación original, siempre con confirmación.
    Si el nombre está ocupado no se reemplaza: lo restaurado se llama "nombre (restaurado)". Lo borrado se
    recuerda 30 días, fuera del límite de la actividad.
25. **Restaurar usa primero la copia del equipo**: si sigue en la Papelera de Windows con el mismo tamaño y
    huella, se copia (el original se queda allí) y no se descarga. Si OneDrive ya no lo tiene, se recupera
    del equipo y se sube. Lo que no vuelve se queda en la Papelera de la app, con el motivo a la vista.
26. **Salir pide confirmación** y explica que sin la app no se sincroniza. Cerrar la ventana solo la oculta.
27. **«Vaciar papelera»** (pedido por el dueño) es el único borrado definitivo. Nunca vacía las papeleras de
    Windows ni de OneDrive: borra uno por uno lo que lista la app. En OneDrive comprueba antes que el
    elemento no esté en uso; en Windows exige mismo tamaño y huella.
28. **Cómo se comporta OneDrive personal (comprobado)**: al restaurar sobre un nombre ocupado ignora el
    nombre pedido y renombra al archivo actual a "nombre(1)"; "borrar para siempre" no hace nada con lo que
    está en su papelera. Por eso restaurar vuelve a poner el nombre del archivo actual, y vaciar saca cada
    elemento de la papelera y lo borra ya fuera, tras comprobar que no está en uso.
29. **Las pantallas hablan de lo que la persona hace, no de cómo funciona por dentro**: sin "OneDrive", "papelera
    de Windows" ni explicaciones de qué se toca o no. Vaciar y restaurar muestran qué están haciendo.
30. **Marco común de pantalla (`PageFrame`)**: título y descripción fijos, contenido en medio y pie solo si hay acciones. Toda pantalla nueva lo usa en lugar de repetir la estructura.
31. **Cerrar sesión borra la configuración de la cuenta** (cuenta, persona y carpetas) y los tokens; solo se conservan la apariencia y el arranque. Al volver se pasa por todo el flujo inicial. Las carpetas que se vuelvan a añadir empiezan sin historia, así que no se borra nada. El correo no se muestra en la interfaz.
32. **Contraseña por persona, como candado y no como cifrado.** Un archivo `.omnisync-acceso` (JSON con sal y huella PBKDF2-SHA256, 600 000 vueltas) en la carpeta de la persona, creado solo si no existe. Se pide al elegir el nombre en un equipo; no se guarda localmente. Quien ya estaba configurado sin contraseña la crea al abrir. Un archivo ilegible nunca se reemplaza. Quien administre la cuenta de Microsoft puede restablecerla borrando ese archivo. Los nombres que empiezan por `.omnisync` están reservados. No impide leer los archivos fuera de la app.
33. **«Vaciar papelera» depende de una operación que las cuentas personales de OneDrive pueden no ofrecer.** Se comprobó con la cuenta real: `permanentDelete` respondió 204 un día y, más tarde, `400 invalidRequest «API not found»`, con restaurar y todo lo demás funcionando. Si pasa, el vaciado se detiene en el primer elemento (sin sacar los demás de la papelera), no borra nada y avisa de que desaparecerá solo a los 30 días. Un 400 al restaurar ya no se toma por «ya no existe»: solo el 404.
34. **Papelera propia en la nube** (reemplaza la 33). Lo borrado por la sincronización se mueve (no se borra) a `OmniSync/<persona>/.omnisync-papelera/<carpeta>/<ruta original>`, fuera de todo lo que se sincroniza y conservando el identificador. Restaurar es mover de vuelta, sin la API de restaurar de OneDrive. «Borrar definitivamente» (y a los 30 días, solo) manda el archivo a la papelera de OneDrive con un borrado normal, que sí funciona; de ahí solo puede recuperarlo quien administre la cuenta, durante otros 30 días. Las carpetas no guardan nada en la nube: al restaurar se vuelven a crear. Lo anterior (entradas sin `@`) sigue con el flujo antiguo. El espacio de lo apartado sigue ocupado hasta el borrado definitivo. Las explicaciones salen de las pantallas y van a Configuración › Políticas y términos.
35. **La lista de la Papelera se lee de la nube** (cada 5 minutos y tras sincronizar): se lista `.omnisync-papelera` de la persona; la ruta sale de las carpetas, el nombre original se recupera quitando «(borrado …)» y la fecha es la de modificación del archivo (la del movimiento). Solo cambia la lista, nunca un archivo. Lo que ya no está allí (restaurado o borrado desde otro equipo) sale de la lista. Las carpetas borradas no aparecen en otros equipos: se recrean al restaurar sus archivos.
36. **Carpetas compartidas entre personas de la misma cuenta.** No se comparte entre cuentas de Microsoft (todos usan la misma). Una carpeta compartida vive en `OmniSync/Compartido/<carpeta>` con un archivo `.omnisync-miembros` (JSON: dueño y miembros por nombre de persona); solo el dueño lo cambia y uno ilegible nunca se sobrescribe. Cada persona ve en «Compartidos» solo donde figura, y decide si sincronizarla. Todos los miembros editan; la papelera de lo compartido vive dentro de esa carpeta. `Compartido` es un nombre reservado. Es un candado de la aplicación, no un cifrado: quien administre la cuenta ve todo, y así se dice en Políticas y términos. Para probar: `--perfil` abre instancias con datos separados.
37. **Entrada «OmniSync» en el panel del Explorador.** Se crea al configurar y se quita al cerrar sesión o quedarse sin carpetas. Abre `%USERPROFILE%\OmniSync`, una carpeta que solo tiene accesos directos (.lnk) a cada carpeta sincronizada, personal o compartida. Solo usa el registro del usuario actual (sin administrador). Solo se borran los accesos directos con la marca «OmniSync» y la carpeta solo si queda vacía; nunca se toca nada dentro de las carpetas sincronizadas. Los perfiles de prueba (`--perfil`) no la crean. No hay iconos de estado como los de OneDrive: exigirían la API de proveedores de nube o un componente del sistema con administrador. El instalador deberá quitarla al desinstalar.
38. **Instalador y actualizaciones con Velopack.** Se instala por usuario, sin administrador, en `%LOCALAPPDATA%\OmniSyncApp`; el id nunca puede ser `OmniSync`, porque desinstalar borra la carpeta de instalación y ahí no deben estar los datos (`%LOCALAPPDATA%\OmniSync`). Desinstalar quita la entrada del Explorador y sus accesos directos, y NO borra los datos de la persona ni ningún archivo sincronizado. Es autocontenido (win-x64): no exige instalar .NET. `tools\empaquetar.ps1` genera `dist\instalador`, con el instalador llamado `OmniSyncApp-v<versión>-Setup.exe`. Las actualizaciones se buscan cada 6 horas, se descargan y se instalan solas reiniciando la app cuando no hay nada sincronizándose (espera hasta una hora; si no, lo reintenta); solo si `omnisync.json` trae la clave `updates` (carpeta o dirección con los archivos de `dist\instalador`). Sin firmar: Windows SmartScreen avisará hasta que se firme.
39. **El archivo que se sube queda bloqueado.** Mientras dura la subida se mantiene abierto en solo lectura: otros programas no pueden guardar cambios ni borrarlo hasta que termina. Es intencional, para no subir una versión a medias ni corromper lo que se sincroniza. Si un programa falla al guardar en ese momento, reintenta al terminar.
