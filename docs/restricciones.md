# Restricciones de un PDF protegido

Auditoría de la 1.3.10-beta.1: qué escribe THOR al proteger, qué respeta al abrir y dónde se comprueba. Los permisos son los de ISO 32000-2, tabla 22.

## Regla

- **El motor manda** (`PdfEngine.Permissions.cs`): cada operación comprueba su permiso aunque la ventana se equivoque. La ventana avisa antes y explica cómo seguir.
- **Leer siempre se puede:** ver, buscar, seleccionar, traducir en pantalla y los lectores de pantalla. El motor entrega ese texto solo si se le pide «para leer» (`Reading`).
- **Un documento nuevo exige poder todo.** Extraer, dividir, combinar, intercalar, reordenar, comprimir y limpiar entregan un archivo sin contraseña ni restricciones: con cualquiera
  puesta, serían una forma de quitarla. Girar y guardar conservan la protección y dependen de su propio permiso.
- **La contraseña de permisos** quita todos los límites. La de abrir, no.

## Matriz

| Restricción | Bit | Qué impide | Encontrado en la 1.3.9 | Ahora |
|---|---|---|---|---|
| Imprimir | 3 y 12 | Imprimir; si solo se permite en baja calidad, a 150 ppp | Se respetaba, pero se perdía al reorganizar, comprimir o limpiar | La copia nueva exige la contraseña de permisos |
| Copiar texto e imágenes | 5 | Ctrl+C, Copiar texto, copiar la traducción, copiar imágenes, exportar a Word, Excel, PowerPoint, texto e imágenes | Se podía copiar con Ctrl+C, con «Copiar texto» y desde la traducción. El motor entregaba el texto a quien lo pidiera | Bloqueado en la ventana y en el motor; se sigue leyendo, buscando y traduciendo |
| Rellenar formularios | 9 (o 6) | Escribir en los campos | En el cifrado de 40 bits, que no tiene este permiso, siempre se podía | En ese cifrado vale el de comentar |
| Comentar | 6 | Notas, marcas, cuadros, dibujos, sellos, respuestas y crear campos | Se respetaba | Igual |
| Modificar el contenido | 4 | Editar texto e imágenes y agregar el texto del OCR | La ventana lo impedía; el motor no lo miraba en el OCR | También en el motor. THOR no edita ningún PDF protegido, ni con todo permitido: primero se quita la protección |
| Reorganizar páginas | 11 | Girar y todo lo que cambie el orden | Bastaba con el permiso de modificar: restringir solo esto no servía de nada | Manda su propio permiso; en el cifrado de 40 bits, el de modificar |

Propiedades mostraba cuatro de las seis; ahora, las seis.

## Pruebas

- `PermissionTests` (motor): las 64 combinaciones, con cada operación que alguna restricción deba impedir; los permisos escritos en el archivo, leídos sin PDFium; contraseña de abrir y de permisos;
  que guardar no afloje nada; y seis archivos protegidos con qpdf, ReportLab, LibreOffice y pypdf, en las revisiones 2, 3, 4 y 6 del cifrado.
- `RestrictionTests` (ventana): portapapeles, atajos, botones, traducción, herramientas de páginas y lote.
- `ProtocolTests`: cada permiso llega a la ventana por separado.

## Límites

- Las restricciones dependen de que cada programa las respete: otro puede ignorarlas. Lo que de verdad cierra un documento es la contraseña para abrir.
- El motor no distingue dibujar una página en la pantalla de dibujarla para imprimir o exportar como imagen: eso lo controla la ventana.
- Una captura de pantalla no se puede impedir, y si se permite imprimir, también se puede imprimir a PDF.
- Los adjuntos se pueden guardar: ningún permiso del formato los cubre.
