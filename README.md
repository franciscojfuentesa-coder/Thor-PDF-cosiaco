# THOR PDF — desarrollo

*Development repository of THOR PDF, a secure, private, local PDF reader and editor for Windows 11. No account, no telemetry, no ads, no network connections. For downloads, manuals and support, see [thor-pdf-public](https://github.com/franciscojfuentesa-coder/thor-pdf-public).*

Creado por **Francisco Caudillo Fuentes**.

Lector y editor de PDF para Windows 11, con licencia Apache-2.0, que procesa los documentos solo en el equipo y dentro de un motor aislado.

> **Aquí se desarrolla y se prueba.** El código puede estar a medio hacer y los paquetes que salen de aquí son de prueba, sin garantía. Para usar THOR PDF, instale la versión estable: [sitio oficial](https://github.com/franciscojfuentesa-coder/thor-pdf-public).
>
> Versión en preparación: **1.4.0-beta.1** · [Cambios](CHANGELOG.md)

## Qué hace esta versión

**Visor (fase 1)**
- Abrir PDF (diálogo, arrastrar y soltar, línea de comandos), incluidos PDF con contraseña; pestañas, cada una con su motor aislado.
- Zoom, ajustes, vista continua, una página o dos páginas; ir a página; pantalla completa (F11); girar la vista.
- Buscar (Ctrl+F), seleccionar y copiar texto, miniaturas e índice, propiedades (Ctrl+D), imprimir (Ctrl+P).
- Enlaces seguros (los externos piden confirmación) y adjuntos (se guardan, nunca se abren ni ejecutan).
- Panel **Seguridad** con autoprueba del aislamiento.

**Organizar (fase 2)**
- Extraer, reordenar, eliminar, girar, dividir y combinar páginas, también con miniaturas arrastrables.
- Comprimir y procesar varios archivos a la vez. El original nunca se modifica.

**Comentar, formularios y seguridad (fase 3)**
- Resaltar, subrayar, tachar (y quitar), notas, dibujo a mano, formas, sellos, cuadro de texto; mover, ajustar y deshacer.
- Firma manuscrita guardada en el equipo (cifrada), con tamaño ajustable.
- Rellenar formularios desde el panel o con clic directamente en los campos de la página.
- Proteger con contraseña para abrir y/o restricciones (AES-256); quitar la protección con la contraseña de permisos.
- Limpiar datos ocultos y ocultar información de forma permanente (redacción).

**Convertir, OCR y traducir (fase 4)**
- Exportar páginas como imágenes o texto; crear un PDF desde fotos e imágenes.
- Reconocer texto (OCR) en español e inglés para que los escaneos se puedan buscar y copiar.
- Exportar un PDF a Word, Excel y PowerPoint, sin necesidad de Office. Con Microsoft Word instalado, la exportación a Word usa Word.
- Crear un PDF desde Word, Excel o PowerPoint: necesita Microsoft Office o LibreOffice (gratuito) instalado.
- Traductor inglés ↔ español sin conexión (motor de Firefox Translations).

**Editar (1.2)**
- Editar el texto de un párrafo, moverlo con guías de alineación y agregar texto nuevo; lo de abajo se corre solo.
- Mover, cambiar de tamaño, agregar, reemplazar y eliminar imágenes. Deshacer hasta 30 pasos.
- Identificar formularios: convertir recuadros, líneas, casillas y círculos en campos rellenables.
- Pantalla de inicio con archivos recientes; una sola ventana con pestañas.

**Preferencias e inglés (1.3)**
- Idioma español o inglés, tema claro u oscuro, color de acento y archivos recientes, sin reiniciar.
- Modos de lectura: original, sepia, oscuro y gris suave (el PDF y la impresión no cambian).

**Comentarios y lectura (1.3.5)**
- Responder, resolver, aceptar, rechazar, cancelar y reabrir comentarios, con historial; panel con búsqueda, filtros y contadores.
- Recuperar los cambios sin guardar si el motor se detiene; aviso al apagar Windows.
- Leer con el teclado, panel lateral que se contrae, barra de página que se oculta y pantalla completa.
- Guardar una copia sin perder contraseña, permisos, firma ni formulario.

**Guardado, avisos y privacidad (1.3.6)**
- El archivo guardado se comprueba entero antes de reemplazar al anterior; aviso si otro programa lo cambió, si se eliminó o si falta espacio.
- Aviso de lo que se perdería al organizar, dividir, combinar o comprimir.
- Limpieza más profunda, con un informe que dice si la verificación fue completa, parcial o fallida.

**Conversiones, edición y organización (1.3.9)**
- Convertir a Word y Excel, rehecho: párrafos, tablas, columnas e imágenes. Lo tapado o invisible no pasa al archivo.
- Cambiar cuadros de texto ya puestos; rehacer; medidas, giro, recorte y transparencia de las imágenes.
- Organizar con miniaturas, copiar páginas entre documentos, intercalar y dividir por tamaño o según el índice.
- Comprimir hasta un tamaño, imprimir las páginas elegidas con o sin comentarios, y OCR por páginas.
- Recordar por dónde iba, buscar sin tildes con lista de resultados, y atrás y adelante.

Todavía no: firma digital con certificado, instalador `.exe`, versión ARM64.

## Compilar en Windows 11

Requisitos: Windows 10/11 x64, [SDK de .NET 10](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`) y PowerShell 7 y conexión a Internet **solo durante la compilación** (motores nativos y paquetes de prueba). El traductor necesita además las herramientas de C++ de Visual Studio y CMake.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Resultado en `artifacts\`:

- `THOR-PDF-<versión>-win-x64-portable\ThorPdf.exe` — la aplicación, lista para ejecutar.
- `THOR-PDF-<versión>-win-x64-portable.zip` y `SHA256SUMS.txt`.

Para seguir: [guía de desarrollo](docs/desarrollo.md) y [compilación y pruebas en GitHub](docs/integracion-continua.md).

## Estructura

| Carpeta | Contenido |
| --- | --- |
| `src/ThorPdf.App` | Interfaz WPF y broker (único proceso con acceso a archivos) |
| `src/ThorPdf.Worker` | Motor aislado: PDFium, qpdf, Tesseract y Bergamot |
| `src/ThorPdf.Sandbox` | Lanzamiento en AppContainer + Job Object |
| `src/ThorPdf.Core` | Protocolo, límites, textos y formato PDF |
| `tests/` | Pruebas automatizadas |
| `native/` | Descarga verificada de dependencias nativas |
| `licencias/` | Textos de las licencias de terceros: van dentro de cada paquete |
| `docs/` | Guía de desarrollo, dependencias, decisiones de arquitectura y manuales |
| `tools/` | Empaquetado, SBOM y ayudas de desarrollo |

## Paquetes de prueba

Los genera GitHub cuando se piden y se borran solos: un ZIP portable, a los 7 días, y un MSIX de prueba, a los 3. **No están firmados por una entidad reconocida**: Windows 11 puede bloquearlos, y conviene abrirlos en Windows Sandbox. Cada uno trae su SHA-256, su SBOM y sus licencias.

**Cambios que hace en el sistema:** al abrir el primer documento, THOR PDF crea un perfil de aislamiento de Windows (AppContainer) llamado `ThorPdf.Worker.Render` y concede a ese perfil permiso de solo lectura sobre su propia carpeta. No instala servicios, no se inicia con Windows y no modifica la configuración de seguridad.

## Privacidad

Política completa: [PRIVACY.md](PRIVACY.md).

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

THOR PDF no envía documentos ni datos a ningún servidor, no tiene telemetría ni publicidad y no requiere cuenta.

Las firmas manuscritas que guarde se almacenan solo en su equipo, en `%LOCALAPPDATA%\ThorPdf\Firmas`, cifradas con DPAPI
para su usuario de Windows. Para quitarlas, elimínelas desde la ventana «Firmar» o borre esa carpeta.

Las contraseñas de los documentos no se guardan, no se registran en logs ni archivos temporales y no pasan por la
línea de comandos; ver [docs/contrasenas.md](docs/contrasenas.md).

## Seguridad

Ver [SECURITY.md](SECURITY.md). Las variables `THORPDF_UNSAFE_NO_APPCONTAINER=1` (desactiva el aislamiento) y `THORPDF_LPAC=1` (aislamiento reforzado experimental) existen solo para diagnóstico.

## Licencia

Apache-2.0: [LICENSE](LICENSE), [NOTICE](NOTICE) y [componentes de terceros](THIRD-PARTY-NOTICES.md). El nombre y el logotipo tienen sus propias condiciones: [MARCA.md](MARCA.md).
