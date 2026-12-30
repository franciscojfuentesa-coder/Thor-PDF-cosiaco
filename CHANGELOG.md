# Registro de cambios

Formato basado en [Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/); versionado semántico. Las versiones publicadas para los usuarios están en [Novedades](https://github.com/franciscojfuentesa-coder/thor-pdf-public/blob/main/NOVEDADES.md).

## [1.4.2] — 2026-12-30

El mismo programa que la 1.4.2-rc.7. Reúne todo lo de la 1.3.10, la 1.4.0, la 1.4.1 y las candidatas de la 1.4.2: se actualiza directamente desde la 1.3.9.

## [1.4.2-rc.7] — en preparación

- Candidata a producción: la 1.4.2-rc.6 más la corrección de «Limpiar datos ocultos» de la rc.3.

## [1.4.2-rc.6] — en preparación

- **Al ir a un cambio, los dos documentos quedan a la misma altura:** antes se centraba cada uno por su cuenta, y con un escaneado quedaban un poco corridos hasta que se movía uno. Ahora se usa la misma regla que al desplazarse.
- **Los cambios dan la vuelta:** después del último, F8 y «Siguiente» vuelven al primero; antes del primero, Mayús+F8 y «Anterior» van al último. También con «Ver de cerca» y con las opciones marcadas.
- **Número de página más cómodo:** un clic lo elige entero, ya no aparece una «×» encima, caben cinco cifras y Esc lo deja como estaba.

## [1.4.2-rc.5] — en preparación

- Candidata a producción: la 1.4.2-rc.4 más la corrección de «Limpiar datos ocultos» de la rc.3.

## [1.4.2-rc.4] — en preparación

- **«Mover juntos» ya no se corre en documentos largos:** al comparar con un escaneado, el segundo documento podía quedar decenas de páginas más atrás. Ahora cada lugar se busca con el mismo texto de la lista de cambios, y da lo
  mismo qué opciones estén marcadas, en qué sentido se avance o qué zoom haya. En un documento de más de 200 páginas casi todos los lugares quedaban corridos; ahora, ninguno.
- **Dos maneras de moverse juntos:** por página, la misma hoja a la misma altura; o por contenido, el mismo texto aunque se hayan agregado o quitado hojas. THOR elige la que conviene y se puede cambiar.
- **Número de página en cada documento:** se ve en cuál va y cuántas tiene, se escribe un número y Enter para ir, y hay botones de anterior y siguiente.
- **Llegar a un cambio:** con un clic, doble clic, Enter o F8, los dos documentos quedan centrados en él y el zoom no se mueve. Marcar o desmarcar una opción ya no lleva de vuelta al primer cambio.
- **Cambios más fáciles de ver:** el elegido lleva un recuadro más grande y con borde, también sobre la foto de un escaneado, y una barra en el borde de la hoja señala cada cambio aunque sea una sola letra.
- **Ver de cerca (F9):** amplía el cambio elegido en los dos documentos y, al volver, recupera el zoom y el lugar que había.

## [1.4.2-rc.3] — en preparación

- Candidata a producción: la 1.4.2-rc.2 más la corrección de «Limpiar datos ocultos», que ahora quita también lo que hay en capas que una página hereda o que nadie usa, comprueba que cada página se siga viendo igual, y
  dice que terminó solo si no quedó nada de lo que se pidió quitar.

## [1.4.2-rc.2] — en preparación

- **Comparar con un documento escaneado da muchos menos cambios falsos:** además de leer la foto con OCR, THOR dibuja las dos páginas y mira cada lugar en que el texto no coincide. Los puntos de un índice, un logotipo leído como
  letras, las rayas de una tabla o una palabra mal leída ya no aparecen como cambios si se ven iguales. Las imágenes de un documento se buscan en la foto del otro, y se avisa de un timbre o una firma que el otro no tiene.
  Un informe de prueba convertido en fotos pasó de 20 cambios falsos a ninguno, y todas las cifras, nombres, fechas y montos cambiados a propósito se siguen encontrando. Se puede desmarcar para ver la lista tal como se leyó.
- **Comparar con una hoja de más o de menos:** los encabezados ya no aparecen todos como cambiados. Y si a cada documento le falta el encabezado en una hoja distinta, ahora se dicen las dos.
- **Leer usa menos memoria:** las páginas que ya se vieron se guardan comprimidas, sin perder un solo punto. Caben muchas más en la mitad del espacio, y volver a ellas sigue sin pedirlas de nuevo al motor.
- **Convertir páginas con fotos a Word y PowerPoint tarda menos:** cada imagen se prepara en cerca de dos tercios del tiempo, y queda idéntica.
- **Un documento que se cierra suelta su archivo antes de darse por cerrado,** también si el cierre se pidió dos veces.

## [1.4.2-rc.1] — en preparación

- Candidata: lo mismo que la 1.4.2-beta.2, sin funciones nuevas. Incluye todo lo de la 1.4.0 y la 1.4.1.

## [1.4.2-beta.2] — en preparación

- **Convertir a Word y PowerPoint usa menos memoria:** el archivo se escribe a medida que se arma, y ninguna foto espera a que estén las demás. Con 60, 200 o 500 páginas la memoria que queda ocupada es casi la misma. El
  resultado no cambia.
- **Si THOR se cae, Windows lo vuelve a abrir,** cuando están activados los borradores o las pestañas de la última vez. Tiene que haber durado un minuto abierto, y no se abre solo al reiniciar el equipo. Si se cayó
  mientras abría las pestañas, la próxima vez las muestra sin abrir ninguna.

## [1.4.2-beta.1] — en preparación

- **Borradores de lo que no ha guardado,** por si THOR o el equipo se cierran de golpe. Vienen apagados; en Preferencias se elige guardarlos 1, 3 o 7 días. Al abrir THOR otra vez, pregunta qué documentos recuperar.
  Quedan cifrados y solo los abre su cuenta de Windows en este equipo. Se borran al guardar, al cerrar el documento, al vencer o al dejar de recordar los PDF que abre. De un PDF con contraseña no se guarda ninguno. Si
  el archivo cambió después, no se le aplica nada.
- **Las pestañas de la última vez,** si se pide en Preferencias. Solo se abre la que está a la vista; las demás, al elegirlas. Un archivo que ya no está lo dice en su pestaña.

## [1.4.1-rc.1] — en preparación

- Candidata: lo mismo que la 1.4.1-beta.2, sin funciones nuevas, más las correcciones de la 1.4.0-rc.1: el recuadro que quedaba al deshacer una nota, y menos memoria al convertir.

## [1.4.1-beta.2] — en preparación

- **Revisar antes de compartir** (Proteger): busca texto e imágenes que alguien tapó y que siguen en el archivo, junto con los datos ocultos, y crea una copia limpia, ocultada y, si se pide, con contraseña. Después
  vuelve a mirar la copia y dice qué quitó, qué quedó y qué no revisa. Avisa si al quitar un comentario queda a la vista lo que tapaba.
- **Comparar documentos escaneados:** el comparador puede reconocer el texto de las páginas que son una foto, si se pide. El resultado es aproximado y lo dice: lo que parece un error de lectura se señala como dudoso y se
  puede ignorar; una cifra distinta, nunca. Una hoja torcida ya no mezcla los renglones: en el contrato de prueba, con 1.500 palabras y la hoja torcida, las diferencias falsas bajaron de 87 a 14.
- **Imprimir a tamaño real,** con un porcentaje o varias páginas por hoja (2, 4, 6 o 9). A tamaño real, 100 mm del documento miden 100 mm en el papel. Si una página no cabe, se avisa antes.
- **Preguntas más claras:** los botones dicen lo que hacen («Guardar», «No guardar», «Reemplazar»), en vez de «Sí» y «No». Entrar nunca acepta algo definitivo, y siguen el tema claro u oscuro.
- **Traducir no cambia los datos:** correos, enlaces, códigos, RUT y cifras quedan como en el original. Antes, el traductor podía inventar otra dirección de correo. Un nombre con su apellido que salga con una letra
  cambiada también se corrige.

## [1.4.1-beta.1] — en preparación

- **Una pestaña en su propia ventana,** para usar dos pantallas: arrástrela fuera de la barra o use su menú del botón derecho. Pasa el mismo documento, con sus cambios sin guardar, su historial y su lugar; no se abre
  otra vez ni queda en las dos. Se devuelve arrastrándola a la barra de la otra ventana.
- **Exportar comentarios** a Excel, CSV o PDF: todos, con página, autor, fecha, texto, estado y a cuál responden. Si no se pueden leer todos, no se guarda nada. Exige que el PDF permita copiar, y ningún texto se ejecuta
  como fórmula.
- El informe del comparador también se puede guardar en **PDF**. En los dos casos el texto se puede buscar y copiar.

## [1.4.0-rc.1] — en preparación

- Candidata: lo mismo que la 1.4.0-beta.6, sin funciones nuevas. Las pruebas de ventana ya no dependen de la que corrió antes.
- Al deshacer una nota, o cualquier otra anotación, desaparece también el recuadro que la señalaba. Si el comentario cambia de lugar, el recuadro lo sigue. Era solo de la pantalla: nunca quedó en el PDF.
- Convertir a Word, Excel y PowerPoint usa menos memoria: cada página se dibuja en el mismo lugar que la anterior, en vez de dejar varias copias suyas hasta que .NET las recogiera.

## [1.4.0-beta.6] — en preparación

- **El formulario ya no se pierde** al insertar, combinar, extraer, dividir, reorganizar o comprimir. Antes los recuadros quedaban a la vista, pero ningún programa los reconocía como campos. Ahora se conserva todo
  lo suyo: valor, nombre, descripción, letra, alineación, obligatorio, opciones, grupos, largo máximo, reglas y orden de cálculo (THOR no ejecuta esas reglas). Si dos documentos usan el mismo nombre de campo, el que
  se agrega pasa a llamarse, por ejemplo, «nombre_2»: con el mismo nombre serían un solo campo y uno perdería lo escrito. Lo mismo al duplicar una página, que así se puede rellenar distinto. Una firma digital
  sigue sin conservarse, y su recuadro queda solo como dibujo. De un formulario XFA quedan los campos corrientes, y se avisa.

## [1.4.0-beta.5] — en preparación

- **Comparar imágenes:** en el comparador, un botón busca también imágenes, sellos y dibujos agregados, eliminados, cambiados o en otro lugar. La misma imagen guardada por otro programa no se confunde con una
  cambiada; si se ve igual pero no es idéntica, se dice. Un logotipo que cambió en todas las páginas es un solo cambio.
- **Ignorar encabezados y pies** al comparar, solo si se pide. El resumen dice cuántos cambios se ignoraron, y nunca da por iguales los documentos si ignoró alguno.
- **Un PDF descargado de internet sigue marcado como tal** después de guardarlo, para que Windows y otros programas lo traten con el mismo cuidado. Una copia guardada con otro nombre lleva la marca, pero no la
  dirección de la que se descargó. Antes se perdía al guardar.
- **Corregido:** al pasar la ventana a un monitor con otra escala, las páginas ya vistas y las miniaturas quedaban borrosas.
- **Guardar informe** de la comparación en Excel, con la página y el texto de antes y de después. Exige que los dos PDF permitan copiar, y ningún texto se ejecuta como fórmula.

## [1.4.0-beta.4] — en preparación

- **Con Ctrl y la rueda, el zoom se acerca a lo que está bajo el cursor**, que no se mueve de ahí. Antes el lugar quedaba donde resultara.
- **Corregido:** con varios pasos de zoom seguidos, cada uno corría un poco la vista y se podía terminar en la página anterior.
- **Botón derecho sobre la página** (o la tecla de menú, o Mayús+F10): un menú corto según lo que haya debajo. Con texto seleccionado, copiar, resaltar, subrayar, tachar, buscarlo o traducirlo; en un comentario,
  abrirlo, su estado o eliminarlo; en un enlace, seguirlo o copiar la dirección; y en la página, poner una nota o un texto justo ahí. Lo que el autor no permite aparece apagado y dice por qué.
- **Zoom alto nítido y con menos memoria:** desde cerca del 400 % se dibuja solo la parte de la página que se ve, y no la hoja entera. Una A4 al 800 % ocupaba 217 MB en imágenes por página. Antes, con la pantalla de
  Windows al 150 % o más, el zoom más alto se veía borroso; ya no.
- **Documentos grandes con menos memoria:** el motor suelta las fotos que ya leyó en vez de guardarlas hasta cerrar el documento. Con un PDF ficticio de 420 MB, frente a la 1.3.10, proteger, limpiar, crear
  campos o comprimir ocupan unos 400 MB menos, y varias operaciones seguidas, cerca de 800 MB menos (ocultar una sola vez, igual que antes). El tope de 2 GB del motor no cambia. Proteger ese archivo tarda 15
  segundos en vez de 12: ahora relee la copia cifrada y comprueba que no le falte nada. Medido en Linux; falta Windows.
- **Lo escrito en los campos ya no se pierde al fijarlos.** Muchos formularios no traen dibujado su contenido. Al ocultar, limpiar, comprimir o armar un documento nuevo sin haber mostrado antes esas páginas, el valor
  podía desaparecer de la copia sin aviso, o no verse en otros lectores. Ahora se dibuja primero.
- **Minimizada, THOR suelta más memoria:** si pasa un rato así y no hay cambios pendientes, el motor de la pestaña que se estaba leyendo también descansa. Al volver, la página está a la vista de inmediato.

## [1.4.0-beta.3] — en preparación

- **Comparar dos documentos** (Herramientas → Comparar): los muestra lado a lado con lo agregado, lo eliminado, lo modificado y lo que cambió de lugar, señalado en las páginas y en una lista que se recorre con
  F8. Reconoce páginas agregadas, eliminadas o movidas, y no confunde un cambio de márgenes, de letra o de columnas con un cambio de texto. Compara solo el texto y dice qué páginas no pudo comparar.
  Todo ocurre en el equipo, con cada PDF en su propio motor aislado.

## [1.4.0-beta.2] — en preparación

Trabajo interno: nada cambia al usar el programa.

- **El visor es una pieza propia** (`Viewer/PageViewer`, `Viewer/PageArea`): ya se pueden mostrar dos documentos a la vez, cada uno con su lugar, su zoom y su motor aislado. La memoria
  de las imágenes sigue siendo una sola, con el mismo tope. Lo necesitan el comparador y las ventanas separadas.
- **Pruebas en Linux** con la misma versión de qpdf que en Windows.

## [1.4.0-beta.1] — en preparación

Privacidad, seguridad e integridad. Todavía sin probar por personas.

- **Corregido: capas ocultas que «Limpiar datos ocultos» no quitaba.** Si el PDF escribe los recursos de sus páginas una sola vez para todas, la capa no se detectaba y su texto seguía en la copia.
  Ahora se encuentra donde esté, y cada cosa que se pidió quitar se busca otra vez en la copia terminada: si queda algo, THOR dice «La limpieza no se completó» y qué quedó. **Las versiones
  hasta la 1.3.9 tienen este defecto:** conviene limpiar de nuevo los archivos con capas que haya compartido.
- **Archivos recientes:** en una instalación nueva, THOR pregunta si los recuerda y mientras tanto no anota ninguno. Si la lista guardada está dañada tampoco anota: la aparta, sin
  borrarla, y pregunta. Quien actualiza conserva su elección.
- **Páginas completas:** antes de entregar una copia, THOR comprueba que a ninguna página le falte su contenido. Si le falta, avisa y no la entrega.
- **Documentos de unos 500 MB:** una operación que no cabe en la memoria permitida avisa antes de empezar, en vez de cerrar el motor a la mitad. Si alcanza con uno nuevo, la ventana
  cambia de motor sola y conserva los cambios sin guardar. El tope de 2 GB sigue igual.
- **Restos temporales:** si Windows o THOR se cierran de golpe a mitad de una conversión, la próxima vez se borran las copias que quedaron. Solo toca archivos de THOR que nadie usa.
- **Esc al arrastrar** un cuadro, una nota, una imagen o un dibujo: cancela aunque el teclado esté en otra parte, como la búsqueda.
- **Zoom:** se escribe en la barra de página o se elige de una lista, y no se pierde el lugar.
- **Corregido:** una hoja o una imagen desmesurada, de más de 65.535 puntos por lado, cerraba el motor al ocultar o comprimir, y una tabla interna
  dañada impedía ocultar o proteger. Aparecieron en una campaña nueva de mensajes y PDF dañados al azar.
- **Nombre y logotipo:** aclaración en [MARCA.md](MARCA.md). La licencia no cambia.
- **Compilación:** las pruebas que esperan un texto que cambió van primero, y se puede invertir el orden para encontrar las que dependen de otra.

## [1.3.10-beta.1] — en preparación

Mantenimiento, sin funciones nuevas. Compilación completa en Windows el 2026-12-29: 1.474 de 1.474 pruebas. No se publica por separado: entra en la 1.4.0.

- **Corregido: las restricciones de un PDF protegido.** Se podía copiar con Ctrl+C, con «Copiar texto» y desde la traducción aunque el autor no lo permitiera; restringir solo
  «Reorganizar páginas» no tenía efecto; y extraer, combinar, comprimir o limpiar entregaba una copia sin ninguna restricción. Ahora se cumplen también en el motor. Cada herramienta
  depende solo de su permiso y la copia conserva la misma contraseña y las mismas restricciones. Agregar páginas de un PDF restringido a otro documento necesita su contraseña de permisos. Leer, buscar y traducir en pantalla se puede siempre. Propiedades muestra las seis. Detalle: `docs/restricciones.md`.
- **Corregido: comprimir un PDF de más de 400 MB** podía quedarse sin memoria.
- **Corregido: ocultar información en un PDF de más de 400 MB después de un OCR o de crear campos** se quedaba sin memoria, y había que guardar, cerrar y volver a abrir. Ya no hace falta: el motor agrega los cambios al documento que ya tiene abierto, en vez de copiarlo entero. Lo mismo para limpiar, también fijando el formulario, proteger y volver a crear campos.
- **Corregido: páginas que perdían su texto y sus fotos.** Al ocultar información en una página con campos, o al limpiar fijando el formulario, otras páginas podían quedar vacías y en tamaño carta si el PDF escribe una sola vez las fuentes, las fotos y el tamaño de la hoja para todo el documento. **La 1.3.9 y las anteriores tienen este defecto:** conviene revisar las copias hechas así. El original no se tocaba.
- **Corregido: copias incompletas si el disco deja de responder** con el documento abierto (un pendrive que se saca, una carpeta de red que se corta). Ahora avisa y no entrega la copia.
- **Si el motor se cierra solo,** el error dice con qué código y qué significa: distingue la falta de memoria de una falla del programa.
- **Corregido: proteger un PDF muy grande** terminaba en «qpdf no pudo cifrar el documento. std::bad_alloc», desde unos 300 MB. También afectaba a Limpiar datos ocultos y a Ocultar información. El original nunca se tocaba. Si aun así falta memoria, el aviso lo dice en lenguaje común.
- **PDFium 8218** (antes 8206), la base de la rama de Chrome 161. Topes al tamaño de fuentes e imágenes, y correcciones de memoria.
- **PCRE2 10.50** en el traductor (antes 10.39, con avisos críticos). Su descarga ahora comprueba el SHA-256.
- **Análisis de vulnerabilidades:** las 23 bibliotecas nativas tienen su versión identificada y 18 se revisan solas; antes, 4. Entran también las que van dentro de otras, como OpenSSL. El resumen dice cuáles hay que revisar a mano.
- **Licencias de terceros:** avisos completos y, dentro de cada paquete, el texto de cada licencia. La compilación se detiene si una biblioteca nueva no trae la suya.
- **Enlaces:** «Acerca de», manuales, privacidad y seguridad llevan al sitio oficial.
- **Política de privacidad en inglés:** faltaba el párrafo sobre los cambios sin guardar, que ya estaba en español.
- **Herramientas de compilación:** acciones de GitHub y `Microsoft.NET.Test.Sdk` al día. No cambian el programa. `xunit.runner.visualstudio` sigue en 2.8.2: la 4.0.2 ejecuta las pruebas en otro orden, y nueve de la ventana todavía dependen de él.

## [1.3.9] — 2026-12-26

Frente a la 1.3.6. El historial de este repositorio empieza después de esta versión.

- **Conversiones rehechas:** Word con párrafos, tablas, columnas, encabezados, imágenes y vínculos; Excel con sus tablas, montos y fechas; texto en orden de lectura; imágenes hasta 600 ppp u otra resolución.
- **Privacidad:** el texto tapado, recortado o invisible ya no pasa al convertir. **La 1.3.6 y las anteriores tienen este defecto:** conviene revisar los archivos convertidos con ellas desde un PDF así. Si el autor no permite copiar, tampoco se convierte.
- **Edición:** cuadros de texto que se pueden cambiar después de guardar, símbolos, aviso antes de cambiar una fuente, y rehacer.
- **Páginas e imágenes:** organizar con miniaturas, copiar entre documentos, dividir por tamaño o según el índice, intercalar; medidas, giro, recorte y transparencia de las imágenes.
- **Compresión** hasta un tamaño, con comparación antes de guardar.
- **Lectura:** recuerda el lugar, busca sin tildes con lista de resultados, atrás y adelante, y pestañas que se mueven y se recuperan.
- **Comentarios:** ordenar, resolver varios, color y ocultarlos en pantalla.
- **OCR por páginas** con resultado antes de agregar, y traducción por párrafos.
- **Impresión** por páginas, con o sin comentarios.
- **Trabajos largos** con avance real y cancelar.
- **Corregido:** al organizar se podían guardar páginas del archivo equivocado; deshacer el movimiento de una imagen no la devolvía; transparencias que se perdían; palabras partidas al convertir.

