# Restricciones de un PDF protegido

Auditoría de la 1.3.10-beta.1: qué escribe THOR al proteger, qué respeta al abrir y dónde se comprueba. Los permisos son los de ISO 32000-2, tabla 22.

## Regla

- **El motor manda** (`PdfEngine.Permissions.cs`): cada operación comprueba su permiso aunque la ventana se equivoque. La ventana avisa antes y explica cómo seguir.
- **Leer siempre se puede:** ver, buscar, seleccionar, traducir en pantalla y los lectores de pantalla. El motor entrega ese texto solo si se le pide «para leer» (`Reading`).
- **Cada operación depende solo de su permiso, y su copia conserva la protección:** las mismas contraseñas, los mismos permisos y el mismo cifrado (`PdfEngine.SameProtection.cs`). Si no se puede
  conservar o comprobar, no hay copia.
- **Un PDF admite una sola protección.** Agregar páginas de un archivo restringido a otro documento las dejaría sin la suya: para eso, y para ocultar, cambiar o quitar la protección, se necesita la
  contraseña de permisos.
- **La contraseña de permisos** quita todos los límites, y las copias de un documento abierto con ella salen sin protección, con aviso. La de abrir, no. Si se da con el documento ya abierto, permite la
  operación, pero la copia sigue protegida: para quitar la protección está Proteger › Quitar contraseña.

## Matriz

| Restricción | Bit | Qué impide | Encontrado en la 1.3.9 | Ahora |
|---|---|---|---|---|
| Imprimir | 3 y 12 | Imprimir; si solo se permite en baja calidad, a 150 ppp | Se respetaba, pero se perdía al reorganizar, comprimir o limpiar | La copia nueva la conserva |
| Copiar texto e imágenes | 5 | Ctrl+C, Copiar texto, copiar la traducción, copiar imágenes, exportar a Word, Excel, PowerPoint, texto e imágenes | Se podía copiar con Ctrl+C, con «Copiar texto» y desde la traducción. El motor entregaba el texto a quien lo pidiera | Bloqueado en la ventana y en el motor; se sigue leyendo, buscando y traduciendo |
| Rellenar formularios | 9 (o 6) | Escribir en los campos; al limpiar, vaciarlos | En el cifrado de 40 bits, que no tiene este permiso, siempre se podía | En ese cifrado vale el de comentar |
| Comentar | 6 | Notas, marcas, cuadros, dibujos, sellos, respuestas y crear campos; al limpiar, quitar los comentarios, las capas ocultas o fijar el formulario | Se respetaba, salvo al limpiar | También al limpiar |
| Modificar el contenido | 4 | Comprimir, limpiar, recortar y cambiar el tamaño de la hoja; editar texto e imágenes y agregar el texto del OCR | La ventana lo impedía; el motor no lo miraba en el OCR | También en el motor. THOR no edita el texto ni las imágenes de ningún PDF protegido, ni con todo permitido: primero se quita la protección |
| Reorganizar páginas | 11 | Girar, organizar, extraer, dividir, combinar e intercalar | Bastaba con el permiso de modificar: restringir solo esto no servía de nada | Manda su propio permiso; en el cifrado de 40 bits, el de modificar |

Propiedades mostraba cuatro de las seis; ahora, las seis.

## Por qué al comienzo una sola restricción lo bloqueaba todo

PDFium arma un documento nuevo vacío y le copia las páginas: sale sin cifrar, y con él se irían la contraseña y las restricciones. La primera corrección de la 1.3.10 no dejaba crear esas copias si faltaba
cualquier permiso. Era seguro, pero de más: a quien solo se le impedía imprimir tampoco podía extraer.

Ahora la copia se vuelve a cifrar con la protección del original, sin conocer la contraseña de permisos. Lo que sirve para comprobarla está en el diccionario `/Encrypt`, y la clave depende además del
identificador del archivo (`/ID`): los dos se llevan tal cual a un PDF sin páginas, qpdf lo abre con la contraseña que usó la persona, le copia lo generado y lo escribe conservando su cifrado. Antes de
entregarlo, PDFium lo abre y comprueba páginas, permisos, revisión y que siga cerrado sin contraseña. La firma digital se pierde igual que en cualquier copia, y se avisa.

Para eso el motor recuerda, mientras está abierto un documento restringido, la contraseña con que se abrió ([detalle](contrasenas.md)).

## Pruebas

- `PermissionTests` (motor): las 64 combinaciones, con cada operación que alguna restricción deba impedir; los permisos escritos en el archivo, leídos sin PDFium; contraseña de abrir y de permisos;
  que ni guardar ni ninguna copia afloje nada (`/O`, `/U` y `/P` idénticos); lo que cada copia conserva; y seis archivos protegidos con qpdf, ReportLab, LibreOffice y pypdf, en las revisiones 2, 3, 4 y 6 del cifrado.
- `RestrictionTests` (la ventana real, en Windows y con motores aislados): portapapeles, atajos, botones, traducción, y organizar, extraer, dividir, intercalar, comprimir, limpiar y lote, abriendo después
  cada archivo guardado.
- `ProtocolTests`: cada permiso llega a la ventana por separado.

## Límites

- Las restricciones dependen de que cada programa las respete: otro puede ignorarlas. Lo que de verdad cierra un documento es la contraseña para abrir.
- El motor no distingue dibujar una página en la pantalla de dibujarla para imprimir o exportar como imagen: eso lo controla la ventana.
- Una captura de pantalla no se puede impedir, y si se permite imprimir, también se puede imprimir a PDF.
- Los adjuntos se pueden guardar: ningún permiso del formato los cubre.
