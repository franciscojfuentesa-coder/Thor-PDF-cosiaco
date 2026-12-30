# Guía de desarrollo

Cómo está hecho THOR PDF, qué reglas sigue y qué problemas ya se resolvieron. Lo demás: [compilación y pruebas](integracion-continua.md) · [dependencias](dependencias.md) · [decisiones de arquitectura](adr/) · [seguridad](../SECURITY.md) · [contraseñas](contrasenas.md).

## Reglas

1. **La integridad del PDF va primero.** Si una operación no se puede hacer de forma segura, se avisa y no se guarda.
2. **Sin red, telemetría ni cuentas** en el programa. Tampoco descarga ni instala programas.
3. **Costo cero.** Una dependencia nueva exige licencia compatible (nada de GPL ni AGPL), versión y SHA-256 fijados, y registro en `docs/dependencias.md` y `licencias/` antes de agregarla.
4. **No regresión.** Lo que funciona no se empeora ni se retira para mejorar otra cosa. No se quitan, debilitan ni desactivan pruebas o protecciones. Una mejora de rendimiento se conserva solo si una medición la demuestra.
5. **Este repositorio es público.** Nada de credenciales, certificados, datos personales, documentos reales ni notas internas. Pruebas y capturas, solo con PDF ficticios. Antes de subir: `pwsh tools/ci/Test-PublicContent.ps1`.
6. **Aquí no se publica nada.** Los flujos solo leen. Los paquetes son de prueba y se borran solos.

Prioridades cuando dos cosas chocan: 1 integridad de los documentos · 2 seguridad y privacidad · 3 conservar las funciones · 4 estabilidad · 5 fluidez · 6 rendimiento y recursos · 7 tamaño de la instalación.

## Arquitectura

.NET 10 y WPF, C#, solo Windows x64. **Ningún paquete NuGet en el programa**; solo en las pruebas (xunit).

| Proyecto | Papel |
|---|---|
| `src/ThorPdf.App` | Interfaz y *broker*: el único proceso que toca archivos del usuario |
| `src/ThorPdf.Worker` | Motor: todo lo que interpreta un PDF. Un proceso por documento, más otros para OCR y traducción |
| `src/ThorPdf.Sandbox` | Lanza el motor en AppContainer sin capacidades y Job Object (1 proceso, 2 GiB) |
| `src/ThorPdf.Core` | Protocolo, límites, textos (`L`) y formato PDF puro (sin Windows): lo más reutilizable |
| `tests/` | `Core.Tests` (lógica), `Engine.Tests` (motor en el mismo proceso), `App.Tests` (ventana real con motores aislados) |

Motores nativos dentro del Worker: PDFium (sin V8 ni XFA), qpdf, Tesseract, Bergamot. Versiones en `native/*/*.lock.json`.

**Protocolo.** Tramas binarias por dos tuberías anónimas heredadas (`Core/Ipc/FrameIO.cs`, `Messages.cs`). Cada lado valida longitudes, rangos y bytes
sobrantes; los topes están en `Core/Limits.cs`. Mensaje nuevo: tipo en `MessageType`, registro y códec en `Messages.cs`, caso en `Worker/EngineLoop.cs`, método
en `App/Engine/RenderClient.cs` y prueba de ida y vuelta en `ProtocolTests`.

**Archivos.** El motor nunca abre rutas: el broker le duplica un *handle* de solo lectura. Así un PDF de cientos de MB no se copia en memoria.

**Cambios sin guardar.** Viven en el motor. El broker guarda en `Engine/ChangeLog` los mismos pedidos, solo en memoria, y los repite si el motor cae (64 MB por
documento, 256 MB en total). Si un cambio nuevo no pasa por ahí, se pierde en una caída.

**Guardar.** Se agrega al final (incremental) y el original queda intacto; se reescribe entero solo cuando hace falta. Siempre se escribe en un
temporal (`App/SafeFile`), el motor lo relee y lo compara (`PdfEngine.Verify`), se mira que nadie haya cambiado el destino (`FileStamp`) y se reemplaza de forma atómica.
Lo que PDFium agrega sin que haya cambiado se quita (`Core/Pdf/IncrementalTrim`); ante la duda, queda. Un cambio nuevo del motor debe anotar su página en `_changedPages`, o solo lo cubrirá la huella SHA-256 (`Seal`). Todo PDF que el motor entregue sale por `SendPdfAsync`, que la anota. Pasos posteriores a PDFium, en `Core/Pdf`: `XrefStreams`, `PdfAppendix`, `ReplyLinks`.

**Permisos.** Los de un PDF protegido se comprueban en `PdfEngine.Permissions`, en cada operación; la ventana solo avisa antes. Una operación nueva del motor lleva su `Require…Allowed` y su línea
en `PermissionTests.Operations`. Lo que entregue un documento nuevo lo pasa por `WithSameProtection` y lo anuncia con `ExpectSameProtection`; va también en `PermissionTests.Copies`
([detalle](restricciones.md)).

**Memoria.** `EngineMemoryPolicy` decide qué motores descansan o se reinician; `RenderCache` es una caché única con tope según la RAM. Una pestaña sin
cambios pierde su motor y lo recupera al volver.

**Dibujo.** De a una página por documento. `Engine/RenderTurns` da el turno a la más cercana a la que se lee, no a la que lo pidió antes; después van enlaces y miniaturas.

**Comentarios.** `Core/Pdf/CommentTree` arma las conversaciones y lo usan la ventana y el motor. Una respuesta es una nota con `/IRT`; un estado, una nota
oculta con `/State`. La marca verde o gris se pinta sobre los píxeles: no va al PDF ni se imprime.

**Idiomas.** El texto en español es la clave: `L.T("…")`, `L.F($"…")` y, en XAML, `{local:T '…'}`. El inglés va en `App/Idiomas/en.json`. Un texto sin traducir hace
fallar la compilación, salvo los mensajes del motor, que se agregan a mano. Los plurales simples los arregla `L`.

## Diseño de la interfaz

- Colores solo por recursos `Thor.*` (`ThorTheme.cs`), nunca fijos: hay claro, oscuro, siete acentos y alto contraste de Windows. Contraste de
  4,5:1 o más, exigido por pruebas.
- Segoe UI Variable, Segoe Fluent Icons (vienen con Windows), cuadrícula de 4 px, sombra solo en lo que flota.
- Siete pestañas por tarea: Inicio, Editar, Comentar, Organizar, Proteger, Convertir y Herramientas. Una fila; lo que no cabe va a «Más».
- Las herramientas apagadas explican qué falta. Lo definitivo va separado y en color de peligro.
- Textos cortos y en lenguaje común, sin jerga. Todo se maneja también con teclado y lector de pantalla.
- Nada flotante tapa la barra de página ni el contenido que se está leyendo.

## Problemas ya resueltos: no repetirlos

**PDFium**
- No escribe referencias entre objetos ni quita claves: por eso existe `ReplyLinks` (marca del mismo largo que se cambia por el enlace en el archivo ya generado).
- Una anotación nueva queda *dentro* de la página hasta que se dibuja o se llama a `FORM_OnAfterLoadPage`. Así no se la puede enlazar y MuPDF no la ve.
- `FPDFAnnot_GetColor` deja de funcionar cuando la anotación tiene dibujo, y PDFium pinta toda nota de amarillo. `DrawNotes` va **antes** de `FORM_OnAfterLoadPage`.
- Con tabla de referencias en un flujo (PDF 1.5+) el guardado incremental sale mal formado. Lo corrige `XrefStreams`. Edge y Chrome no lo delatan; qpdf sí.
- `FPDFAnnot_GetLinkedAnnot` ignora anotaciones sin `/Type` (pypdf no lo escribe).
- Al cambiar texto carga todos los objetos y el guardado incremental los agrega otra vez: el archivo se duplicaba. `IncrementalLimit` lo corta y
  se reescribe entero, salvo con firma o contraseña.
- El guardado incremental vuelve a escribir **todo objeto que se haya leído**, no solo lo cambiado: ver veinte páginas con fotos y poner una nota sumaba 14 MB. Lo
  corrige `IncrementalTrim`.
- Un dibujo de anotación con su `/BBox` lejos del origen no se ve en páginas giradas con MuPDF (SumatraPDF). THOR lo dibuja desde el origen (`DrawNote`).
- Al incrustar una fuente anota un solo código por dibujo, el último: con Arial, los espacios quedaban como U+00A0 y los guiones como U+00AD. Lo evita `FontCodes`.
- `FPDFText_GetFontSize` da el tamaño declarado, no el que se ve: hay que multiplicarlo por la escala de `FPDFText_GetMatrix`. Sin eso, las conversiones partían palabras.
- Guardar purga lo eliminado y cambia la numeración de las anotaciones: no conservar índices después.
- `FPDFPageObj_SetMatrix` no marca una imagen como cambiada: al deshacer volvía su recuadro, pero no ella. Después hay que llamar a `FPDFPageObj_Transform` sin mover nada.
- Escribe cada transparencia una sola vez y la borra al quitar un objeto que la usaba: otro con la misma quedaba opaco. Lo evita `RenewTransparency`.
- Reemplazar los datos de una imagen le quita su máscara. `HasMask` lo averigua dibujándola, porque no hay cómo preguntarlo.

**Aislamiento y empaquetado**
- El motor es `WinExe`: uno de consola necesita `conhost.exe` y el Job Object lo impide (0xC0000142).
- Ninguna DLL de MinGW en la carpeta principal: qpdf y Tesseract traen las mismas con otras versiones, y en MSIX Windows busca primero ahí (error 127).
- .NET admite **un solo** buscador de DLL por programa (`SetDllImportResolver`): con qpdf y Tesseract en el mismo motor, el segundo fallaba. Todos se registran en `NativeModules`.
- Un MSIX lleva su propio número, que no es la versión visible: sale de `packaging/msix/versiones-store.json`. Versión nueva sin su línea ahí: la compilación se detiene al comienzo.

**qpdf**
- PDFium carga el documento **entero** en memoria al escribirlo completo (`FPDF_NO_INCREMENTAL`) y al rehacer una página (`FPDFPage_GenerateContent`), y guarda las fotos de cada página que abre hasta que se
  cierra el documento. Con 420 MB abiertos desde la memoria, ocultar no cabía en los 2 GiB. Ahora la página la reemplaza qpdf, los campos se fijan por partes en el mismo búfer (`AppendInPlace`) y la
  comprobación reabre la copia cada cierto tiempo. En el peor caso medido en Linux (todo leído y un campo en cada página) usa cerca de 1,7 GB.
- Con un campo y todo leído, PDFium vuelve a escribir el documento entero **aunque nada haya cambiado**. Si `IncrementalTrim` no quita también ese caso, quedan 880 MB, no cabe lo siguiente y se hace otra
  copia entera: era lo que agotaba la memoria. `PdfEngine.WholeCopies` anota cada copia entera y su motivo; las pruebas exigen que no haya ninguna.
- `FPDFPage_Flatten` solo mira lo que la página tiene escrito: si hereda las fuentes, las fotos o el tamaño, queda vacía y en tamaño carta. Antes hay que pasar por `WithOwnAttributes`.
- Si no puede leer una parte del archivo, PDFium la omite **sin avisar**. Toda copia que se entregue pasa por `RequireWholeSource`.
- Un documento abierto sobre una memoria se cierra **antes** de soltarla o borrarla, también cuando algo falla.
- `qpdf_write` arma el archivo entero en su memoria y lo duplica al crecer: con 300 MB superaba los 2 GiB del motor (`std::bad_alloc`). Se escribe con `WriteWithQpdf`, que lo recibe por partes. Las copias intermedias van en `NativeBuffer` y se sueltan apenas sobran.

**WPF**
- Tomar o soltar el ratón (`CaptureMouse`, `ReleaseMouseCapture`) entrega **en el acto** un `MouseMove` con la posición real, antes de volver. Al terminar un arrastre: primero olvidar sus campos, después quitar la figura y al final soltar el ratón (`MainWindow.Gestures`). Si no, el arrastre empieza de nuevo y su figura queda sin dueño.
- Asignar una lista nueva en cada cambio deja miles de elementos vivos en las vistas de WPF. Usar una sola colección y avisar `Reset` (`CommentList`).
- `Measure` con las mismas medidas devuelve un tamaño viejo si solo cambió un hijo. Recolocar en `SizeChanged`.
- Durante un apagado, WPF ignora «Cancelar»: se atiende `WM_QUERYENDSESSION`.
- Lo que se pide con una tecla mientras el motor está ocupado se puede pedir dos veces. Deshacer y rehacer van por `InTurnAsync`, y un cambio nuevo del documento debe abrir `Changing()`: si no, Ctrl+Z puede pasar de largo.
- El visor es uno solo para todas las pestañas, y al volver de Inicio se arma de nuevo: anotar el lugar **antes** de cambiar y restaurarlo cuando esté listo (`ShowLastPlace`).
- La página actual se busca por la posición de las filas (`PageInView`), no por las páginas que avisaron `Loaded`: ese aviso llega después de moverse la vista.
- Cambiar entre claro y oscuro devuelve la vista al comienzo, con el mismo visor y el mismo panel. Se detecta con un pincel del tema (`WatchTheme`) y se repone el lugar.
- Escribir un texto de la ventana dentro de `ScrollChanged` obliga a distribuirla otra vez: las pausas al arrastrar la barra casi se duplicaban. Se escribe una vez, con prioridad `Background`.
- `VirtualizingStackPanel` deja un momento las filas que ya no se ven colocadas a continuación de las visibles: su posición no sirve (`ShownRow`).
- Un elemento con `Margin.Left` queda recortado si crece y no cabe: medir lo que piden sus hijos (`PlacePageBar`).
- Las imágenes viven fuera de la memoria de .NET: sin una recolección explícita, cerrar pestañas no la devuelve.

**Office**
- No basta con conocer los tipos de ventana de Office para saber si pregunta algo: `OfficeWatch` cuenta cualquiera que quede esperando, y siempre hay un botón para mostrarla. En GitHub no hay Office: lo que dependa de él se prueba a mano.

**Archivos**
- Si se generan varios intentos y se guarda uno que no es el último, la comprobación debe conocerlo: el motor recuerda las últimas copias (`_recentCopies`).
- En FAT32 un archivo borrado conserva su nombre mientras alguien lo tenga abierto; en NTFS no.
- Windows deja cambiar de nombre un archivo de solo lectura: hay que mirar el atributo antes de reemplazar.
- Agrandar un búfer nativo de cientos de MB exige el viejo y el nuevo a la vez: pedir el tamaño final desde el principio.

**Motor y conversiones**
- Cancelar un pedido de `RenderClient` a mitad deja ese motor detenido. Con el del documento abierto se termina el pedido y se mira la cancelación **entre páginas** (`ClientPages`); cortar de inmediato, solo en motores propios y
  temporales (OCR, traducción, imágenes a PDF).
- Dos `PdfEngine` abiertos a la vez en un mismo proceso hacen caer a PDFium: en las pruebas, de a uno.
- Lo que una conversión entrega sale de `GetPageContent`, que descarta lo tapado, invisible, apagado o fuera de la hoja (`InkMap`). No convertir desde `GetPageLayout`, que lo trae todo.
- Bergamot traduce cada renglón por separado: hay que darle párrafos enteros (`TranslationText`).
- El conversor se mide con `tools/desarrollo/conversiones/`. Que el archivo abra no prueba nada: mirar validez, parecido y edición por separado.

**Pruebas**
- Un clic simulado con `RaiseEvent` no cierra los botones `IsCancel`: llamar a `OnClick` (`ConversionWindow.Click`).
- Un diálogo que nadie cierra cuelga la prueba y arruina las siguientes. `WpfThread` dice cuál era y lo cierra.
- Mover el cursor real (`SetCursorPos`), no eventos simulados, y esperar a que el clic llegue antes de moverlo otra vez. Para el foco entre programas y las teclas, `RealInput`.
- Probar también con una página que tarde en dibujarse: con una liviana no se ven los problemas de orden.
- Una ventana cerrada sigue viva y trabajando si dejó un `DispatcherTimer` en marcha o quedó suscrita a un evento estático: detenerlo y soltarlo en `Closed`. Las pruebas abren cientos de `MainWindow`, y se volvían cada vez más lentas.
- Una prueba «intermitente» puede ser una que siempre tarda casi lo mismo que su límite: mirar cuánto demora cuando pasa (`--logger "console;verbosity=normal"`).
- La memoria privada del proceso de pruebas depende de lo que corrió antes: medir después de una recolección agresiva.
- Validar los PDF guardados con **otros** programas, no solo con THOR y PDFium.
- Conservar una mejora de rendimiento solo si la medición lo demuestra.

## Seguridad en el código

- Una prueba prohíbe en `src/`: `File.AppendAllText`, `Console.Write`, `Debug.Write`, `Trace.Write`, `EventLog`, `ILogger`. No hay registros.
- Las contraseñas no van a registros, temporales, argumentos ni mensajes de error.
- Toda entrada del motor y del PDF se considera hostil: límite, validación y prueba con datos dañados.
- `THORPDF_UNSAFE_NO_APPCONTAINER` y `THORPDF_LPAC` son solo para diagnóstico.

## Metodología

1. Rama propia desde `main` y pull request. `main` siempre compila y pasa todas las pruebas.
2. Si algo es incierto, primero una prueba de viabilidad pequeña.
3. Ciclo `beta` → `rc` → final. El número está en `Directory.Build.props`, con su línea en `packaging/msix/versiones-store.json`; el detalle, en `CHANGELOG.md`.
4. Cada cambio lleva pruebas, textos en los dos idiomas, y manual en español e inglés si se nota al usar el programa.
5. Mensajes de commit en español, breves, con el correo reservado de GitHub (`@users.noreply.github.com`).

Código: comentarios en español que digan el **porqué**; clases parciales por tema (`PdfEngine.*`, `MainWindow.*`); nombres en inglés. Algunos archivos tienen BOM o CRLF: conservarlos.

## Revisar sin gastar una compilación

La ventana y el aislamiento solo se prueban en Windows. Desde Linux se puede adelantar bastante:

| Herramienta | Qué hace |
|---|---|
| `dotnet build ThorPdf.slnx -c Release -p:EnableWindowsTargeting=true` | Compila todo, también la ventana |
| `tools/desarrollo/motor-en-linux/probar.sh [filtro]` | Pruebas del motor. Necesita `qpdf`; con `tesseract-ocr`, también las de OCR |
| `tools/desarrollo/faltan-traducciones.py` | Textos sin traducir |
| `tools/desarrollo/verificar-lectores.py` | Abre los PDF guardados con otros lectores |
| `tools/desarrollo/conversiones/` | Mide la calidad de las conversiones con documentos inventados |
| `tools/desarrollo/comparar-versiones/` | Compara dos versiones en el mismo equipo (Windows). En GitHub: «Run workflow» con `medir`, por ejemplo `navegar-mixto-1000 pestanas`, y `base` |
| `tools/desarrollo/esperar-ci.sh` | Espera la compilación de GitHub y resume el resultado |
