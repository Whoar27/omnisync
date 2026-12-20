# Sincronización segura

Ningún diseño garantiza cubrir todos los escenarios. Por eso las reglas están pensadas para que un
caso no previsto termine en una copia de más o en una pausa, nunca en una pérdida.

## Reglas inviolables
1. **La sincronización no borra nada de forma definitiva** (la única excepción es «Vaciar papelera», que
   pide la persona y confirma: borra lo que lista la Papelera de la app y solo copias idénticas).
   Siempre a una papelera (la propia de la nube en `.omnisync-papelera`, o la de Windows). Si la
   papelera no está disponible, no se borra.
2. **Nunca se escribe sobre el archivo final.** Se descarga a un temporal en el mismo volumen, se
   verifica tamaño y hash, se fuerza a disco y se reemplaza de forma atómica.
3. **Se vuelve a comprobar antes de actuar.** Si el origen o el destino cambiaron desde que se
   planificó la operación, se cancela y se vuelve a planificar.
4. **Ausencia no es borrado.** Carpeta raíz inexistente, disco desconectado, permiso denegado o
   escaneo incompleto detienen ese par; no generan borrados.
5. **Modificar gana a borrar.** Si un lado borró y el otro modificó, se restaura el modificado.
6. **Ante la duda, se conservan las dos versiones.**
7. **El estado base solo cambia tras confirmar** que la operación terminó en ambos lados.
8. **El cursor de cambios de la nube solo avanza** en la misma transacción que guarda esos cambios
   como trabajo pendiente.
9. **Borrados masivos requieren confirmación** (más de 50 archivos o más de la cuarta parte de un par,
   con un mínimo de 10).
10. **Si la base de datos no es fiable, no se borra nada.** Se reconstruye comparando contenidos.

## Cómo decide: comparación de tres vías
Para cada elemento se comparan **base** (último estado sincronizado), **local** y **nube**.

| Local respecto a base | Nube respecto a base | Acción |
|---|---|---|
| Igual | Igual | Nada |
| Cambió | Igual | Subir |
| Igual | Cambió | Descargar |
| Cambió | Cambió, mismo contenido | Actualizar base |
| Cambió | Cambió, distinto | Conflicto: conservar ambos |
| Borrado | Igual | Mover el archivo a `.omnisync-papelera` de la persona (nunca borrarlo) |
| Igual | Borrado | Enviar a papelera de Windows |
| Borrado | Cambió | Descargar |
| Cambió | Borrado | Subir de nuevo |
| Sin base | Existe en ambos, distinto | Conflicto: conservar ambos |

Los avisos del sistema de archivos solo sirven para reaccionar rápido. La verdad sale de escanear:
al arrancar, al reconectar, al despertar el equipo, si se pierden avisos y periódicamente. Así se
detectan los cambios hechos con la app cerrada. Las fechas nunca deciden quién gana.

## Interrupciones
Cada operación se anota en un diario antes de empezar y se cierra al terminar. Al arrancar, las
operaciones abiertas se verifican contra el estado real y se repiten o se descartan; repetirlas
no debe causar daño.

| Momento del apagón o cancelación | Resultado esperado |
|---|---|
| Descargando | El archivo original intacto; queda un temporal que se continúa y se verifica entero |
| Entre reemplazar y anotar | Al arrancar, el contenido coincide con la nube: se actualiza la base |
| Subiendo por fragmentos | Se pregunta al servidor qué recibió y se reanuda; si caducó, se reinicia |
| Después de subir, antes de anotar | Se compara el hash: no se duplica |
| Borrando | Se comprueba si ya está en la papelera |
| Escribiendo la base de datos | SQLite deshace la transacción incompleta |

## Otros escenarios que deben tener prueba
| Escenario | Respuesta |
|---|---|
| Archivo abierto o bloqueado | Reintentar más tarde y avisar |
| Archivo cambiando mientras se sube | Descartar esa subida y reintentar al estabilizarse |
| Disco lleno o cuota agotada | Pausar lo que escribe y avisar |
| Nombre o ruta no válidos en OneDrive | Marcar y avisar; no renombrar sin permiso |
| Mayúsculas: nombres que solo difieren en eso | Tratar como conflicto |
| Enlaces simbólicos y uniones | No seguirlos |
| Archivos solo en línea de otro proveedor | No leerlos ni tratarlos como borrados |
| Carpeta que ya sincroniza el OneDrive oficial | Advertir y no sincronizarla |
| Carpeta raíz movida o renombrada | Pausar y preguntar |
| Carpetas sincronizadas anidadas | No permitirlas |
| Renombrar o mover | Reconocerlo por identificador; no borrar y volver a subir |
| Cursor de cambios caducado (410) | Listado completo sin borrar nada automáticamente |
| Archivo sacado en la nube de la carpeta sincronizada | Va a la Papelera de Windows, como un borrado |
| Límite de peticiones (429) | Respetar Retry-After |
| Archivo renombrado, borrado o cambiado con la subida a medias | Se cancela esa subida: reserva el nombre en OneDrive |
| Papelera desactivada, o algo que no cabe en ella | Se comprueba antes: no se borra y se avisa |
| Sesión revocada o cuenta distinta | Pausar; no mezclar datos de otra cuenta |
| Carpeta borrada en un lado con algo nuevo en el otro | Se recupera la carpeta |
| Archivo contra carpeta, o dos elementos que quieren el mismo nombre | Lo local se aparta con otro nombre |
| Movimientos de carpetas que dependen entre sí | Una carpeta por ronda; si no avanza, se olvida la base y se copia, sin borrar |
| Dos nombres en el mismo lado que chocan, o rutas que salen de la carpeta | Se pausa el par |
| Base de datos dañada | Se aparta sin borrarla, se crea otra y no se borra nada |
| Dos instancias de la app | Solo se permite una |
| Errores repetidos | Espera creciente y estado visible; nunca descartar el trabajo pendiente |
| Restaurar algo cuyo nombre ya está ocupado | Vuelve con otro nombre; no se reemplaza nada |
| Restaurar y la copia sigue en la Papelera de Windows | Se copia de ahí si es idéntica; no se descarga |
| Vaciar la Papelera con algo ya restaurado por otro lado | No se borra: solo sale de la lista |
| Vaciar la Papelera y la copia del equipo no coincide | La copia se queda en la Papelera de Windows |
| Otro equipo borró algo | Aparece en la Papelera de este equipo al releer la nube; un fallo al leer deja la lista como estaba |
| Carpeta compartida: se quita a alguien del acceso | Deja de sincronizarla en su equipo en la siguiente ronda; sus archivos locales no se borran |
| Carpeta compartida: archivo de miembros dañado o ilegible | Nadie la ve ni la cambia; nunca se sobrescribe; no se toma por «sin acceso» |
| Carpeta compartida: se borra un archivo | Va a la papelera de `Compartido`; cualquier miembro lo ve y puede restaurarlo |
| Borrar dos archivos con el mismo nombre | Los dos se conservan en la papelera (el segundo lleva «borrado» y la fecha) |
| Restaurar con el nombre ocupado, aquí o en la nube | Se mueve con «nombre (restaurado)»; el actual no se toca |
| Borrar definitivamente | El archivo pasa a la papelera de OneDrive; si ya no está en la papelera propia, no se toca |
| Pasan 30 días en la papelera propia | Pasa solo a la de OneDrive, sin tocar copias del equipo |
| Restaurar varios y alguno falla | El que falla sigue en la Papelera, dentro de su carpeta |
| Elegir persona: leer su contraseña falla o el archivo está dañado | No se crea otra encima ni se entra: se avisa. «No hay candado» solo si la nube dice que no existe |
| Dos equipos crean la contraseña del mismo nombre a la vez | Gana el primero; el otro se compara con el que ya está |
| Contraseña floja al crear | No se crea nada en la nube |
| El archivo del candado en la carpeta de la persona | No es una persona ni forma parte de ninguna carpeta sincronizada; la sincronización no lo toca |
| Cambiar la contraseña con la actual mal, o la nueva floja | No se cambia nada |
| Cambiar la contraseña y el archivo cambió en otro equipo mientras tanto | Se rechaza (versión distinta); no se pisa |
