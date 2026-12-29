# Inventario de dependencias

Toda dependencia nueva se registra aquí antes de añadirse, con licencia, origen y justificación. La SBOM (CycloneDX) se genera en cada compilación.

| Dependencia | Versión | Tipo | Licencia | Se distribuye | Verificación |
| --- | --- | --- | --- | --- | --- |
| .NET SDK / Runtime | 10.0 (LTS) | Plataforma | MIT | Sí (portable) | Firmado por Microsoft |
| PDFium (pdfium-binaries) | chromium/8218 (PDFium 161.0.8218.0), sin V8 ni XFA; fijada en `native/pdfium/pdfium.lock.json` | Nativa | BSD-3 / Apache-2.0 | Sí | SHA-256 fijado |
| xunit | 2.9.3 | Pruebas | Apache-2.0 | No | Archivo de bloqueo NuGet |
| xunit.runner.visualstudio | 2.8.2 | Pruebas | Apache-2.0 | No | Archivo de bloqueo NuGet |
| Microsoft.NET.Test.Sdk | 18.13.0 | Pruebas | MIT | No | Archivo de bloqueo NuGet |

El programa no usa paquetes NuGet: los de la tabla son solo de las pruebas. qpdf, Tesseract y Bergamot se detallan abajo.

## qpdf (desde 0.3.0-alpha.16)

- Versión 12.4.4. Origen: versiones oficiales de https://github.com/qpdf/qpdf, paquete `qpdf-<versión>-mingw64.zip`.
- Verificación: `native/fetch-qpdf.ps1` compara el SHA-256 con el bloqueo `native/qpdf/qpdf.lock.json` o, la primera
  vez, con el resumen que GitHub publica para el archivo.
- Uso: solo la API en C (`qpdf_read_memory`, `qpdf_set_r6_encryption_parameters2`, `qpdf_write`) dentro del motor aislado.

## Tesseract OCR (desde 0.4.0-alpha.3)

- Origen: instalador oficial para Windows x64 publicado en https://github.com/tesseract-ocr/tesseract/releases
  (versión 5.5.6) y datos de idioma de https://github.com/tesseract-ocr/tessdata_fast (commit fijado).
- Verificación: `native/fetch-tesseract.ps1` comprueba el SHA-256 del instalador y de cada archivo de idioma contra
  `native/tesseract/tesseract.lock.json`. El instalador no se ejecuta: se abre con 7-Zip y se copian solo las 30 DLL
  que necesita libtesseract (lista fija en el bloqueo, calculada a partir de sus importaciones); se omiten las
  herramientas de entrenamiento.
- Ubicación: carpeta `ocr` junto al programa; qpdf va en su propia carpeta `qpdf` (sus bibliotecas MinGW tienen los
  mismos nombres con versiones distintas). Ninguna DLL de MinGW queda en la carpeta principal, porque en la versión
  instalada (MSIX) Windows busca primero allí. Cada motor se carga con búsqueda restringida a su carpeta y a System32.
- Nota: libcurl y libarchive son dependencias de libtesseract (lectura de imágenes por URL o comprimidas) que THOR PDF no usa:
  se distribuyen sustitutos propios sin red, y no las bibliotecas que solo ellas necesitaban (libssh2 y otras).

## Traductor local: bergamot-translator (desde 0.4.0-alpha.7)

- Origen del motor: https://github.com/mozilla/translations (commit fijado), compilado en CI por
  `native/build-bergamot.ps1` (en caché mientras no cambien sus fuentes). Modelos base inglés↔español descargados del
  servicio de modelos de Firefox y verificados por tamaño y SHA-256 contra `native/bergamot/bergamot.lock.json`.
- En tiempo de ejecución, el motor aislado vuelve a verificar cada archivo de modelo contra `traductor/manifest.json`
  antes de cargarlo. Decisión y hallazgos: `docs/adr/0007-traductor-local-bergamot.md`.
- PCRE2 10.50: la descarga la compilación de ssplit-cpp. `native/bergamot/Set-Pcre2.ps1` le cambia la versión y le agrega el SHA-256, ambos en `bergamot.lock.json`, y se detiene si ese archivo de Mozilla ya no es como se espera. Al terminar se comprueba que la DLL lleve esa versión.


## Cadena de suministro (desde 0.4.0-beta.8)

| Control | Dónde | Qué hace |
|---|---|---|
| Versiones y hashes fijados | `native/*.lock.json`, `Directory.Packages.props` | Cada descarga se verifica con SHA-256; si no coincide, la compilación se detiene. |
| Caché de descargas verificada | `native/Descargar.ps1` | Lo descargado de PDFium, qpdf y Tesseract se guarda con su SHA-256 como nombre, y se compara otra vez con el bloqueo en cada uso. Si no coincide, se descarta y se descarga. |
| Caché de compilación verificada | `native/build-bergamot.ps1` | Al restaurar la caché del traductor se comprueban el SHA-256 del motor (anotado al compilarlo) y de cada modelo (contra el bloqueo). Si algo no coincide, se recompila. Las cachés de pull requests no se usan en `main`. |
| Identidad de cada biblioteca | `native/identidad.json`, `tools/ci/Test-Identity.ps1` | Qué versión es cada DLL nativa y qué lleva dentro, atado a su SHA-256. Si una DLL cambia o es desconocida, la compilación se detiene hasta averiguarlo. |
| SBOM | `tools/New-Sbom.ps1` → `THOR-PDF-<versión>-sbom.cdx.json` en cada versión | Inventario CycloneDX 1.5 de lo que realmente se publica: cada DLL nativa y lo que lleva dentro, con versión, SHA-256, CPE y si su análisis es automático o manual; los paquetes de .NET incluidos; datos de idioma y modelos. Su hash va en `SHA256SUMS.txt`. |
| Vulnerabilidades (cada compilación) | `build.ps1` y fase 4 del CI | `dotnet list package --vulnerable` (avisos de GitHub para NuGet) detiene la compilación. Grype revisa la SBOM (NVD y avisos de GitHub): informe completo en el resumen; la compilación falla y no entrega paquetes si hay una vulnerabilidad crítica con corrección disponible. |
| Cobertura del análisis | `tools/ci/Write-Coverage.ps1` | El resumen dice cuántas bibliotecas se revisaron y nombra las que no, con su motivo. Un análisis que no se completó no se muestra como «sin vulnerabilidades». |
| Avisos de PDFium | `tools/ci/Watch-Pdfium.ps1` | Busca los avisos de Chrome que nombran a PDFium, posteriores a `chromeRevisado` (`pdfium.lock.json`). Solo informa: un número de versión no basta para saber si alcanza a la nuestra. |
| Vulnerabilidades (cada semana) | `.github/workflows/vigilancia.yml` | Grype sobre la SBOM de la última compilación de `main`, con su cobertura; avisos de PDFium, y comparación de PDFium, qpdf y Tesseract con su última versión. |
| Actualizaciones propuestas | `.github/dependabot.yml` | Acciones de GitHub y paquetes NuGet, semanal, por pull request. Se compila [a pedido](integracion-continua.md#paquetes-y-almacenamiento), y siempre antes de incorporarlo. |
| Compilación en GitHub | `.github/workflows/ci.yml` | Acciones fijadas por hash de commit; permisos de solo lectura; credenciales no persistidas; ninguna credencial guardada. |
| Licencias de terceros | `licencias/`, `tools/ci/Test-Licenses.ps1` | La compilación se detiene si una DLL del paquete no tiene dueño en `licencias/componentes.json`, o si falta su aviso o su texto. |
| Flujos de solo lectura | `tools/ci/Test-Publication.ps1` | La compilación se detiene si un flujo usa una credencial guardada, apunta a otro repositorio, pide permiso de escritura, publica, usa un ejecutor de pago o una acción sin fijar. |
| Contenido público | `tools/ci/Test-PublicContent.ps1`, `.github/workflows/contenido.yml` | En cada subida: credenciales, certificados, correos personales, metadatos de imágenes y documentos internos. |

### Qué obliga cada licencia

Lo que ve el usuario está en [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). Resumen, que no reemplaza a un abogado:

| Licencia | Componentes | Obligación | Cómo se cumple |
|---|---|---|---|
| MIT, BSD, Apache-2.0, zlib, libpng, 0BSD y similares | La mayoría | Conservar el aviso y el texto. **No** piden entregar código | `licencias/`, dentro de cada paquete |
| **MPL-2.0** | bergamot-translator, Eigen y los modelos | Decir dónde está el código fuente, **incluidos los cambios** a sus archivos. No alcanza al código propio que lo usa | Enlaces al *commit* exacto y los dos cambios, que son de una línea cada uno, en los avisos |
| **GPL-3.0 con excepción** | `libgcc` y `libstdc++`, que trae qpdf | La excepción permite usarlas en un programa con cualquier licencia. Conservar el texto e indicar las fuentes | Texto y enlaces en los avisos. No se modifican |
| Términos de Microsoft | Cuatro DLL de WPF | Distribuirlas solo como parte del programa | Van sin cambios dentro del paquete |

Los paquetes hasta la 1.3.9 no llevaban la mayoría de estos textos. Se corrige con la 1.3.10 y, para los ya entregados, con lo publicado en el [sitio oficial](https://github.com/franciscojfuentesa-coder/thor-pdf-public).

Conviene guardar una copia del código de Mozilla en el *commit* fijado: si desapareciera de GitHub, la obligación de ofrecerlo seguiría.

### Procedimiento para actualizar una dependencia nativa

1. Revisar las notas de la nueva versión (seguridad incluida) y su licencia. Si cambió, o si trae una biblioteca nueva, actualizar `licencias/` y los avisos.
2. Cambiar en el archivo de bloqueo la versión, la URL y el SHA-256 publicado por el proyecto (o calculado sobre la
   descarga oficial y contrastado con el resumen de GitHub).
3. Anotar en `native/identidad.json` la versión y el SHA-256 de cada DLL que cambió, y de lo que lleva dentro. En PDFium, revisar hasta qué versión de Chrome están sus correcciones y anotarla en `chromeRevisado`.
4. Ejecutar el CI: la compilación verifica el hash, las pruebas y la SBOM; Grype revisa la nueva versión.
5. Registrar el cambio en CHANGELOG.md y probar en Windows Sandbox la función afectada (abrir, OCR, traducir…).

Última revisión completa: 2026-12-27.

La fijación de versiones no frena los parches: la vigilancia semanal y Dependabot avisan, y el cambio es un archivo de
bloqueo más una ejecución del CI.
