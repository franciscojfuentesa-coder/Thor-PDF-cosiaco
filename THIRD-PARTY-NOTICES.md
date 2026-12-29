# Avisos de terceros — THOR PDF

*English: third-party notices. Full license texts are in the `licencias` folder. Source code for the MPL-2.0 components: see [Source code](#source-code).*

THOR PDF © 2026 Francisco Caudillo Fuentes, con licencia Apache-2.0 (archivo `LICENSE`, o `LICENSE.txt` junto al programa). Incluye los componentes de abajo, cada uno con su
propia licencia. Los textos completos están en la carpeta `licencias`, junto al programa y en <https://github.com/franciscojfuentesa-coder/thor-pdf-public>.

| Componente | Dónde se usa | Licencia | Texto | Origen |
| --- | --- | --- | --- | --- |
| .NET Runtime y Windows Desktop Runtime | Programa | MIT | [dotnet.txt](licencias/dotnet.txt) | <https://github.com/dotnet/dotnet> |
| PDFium | Lectura, dibujo y formularios | BSD-3-Clause AND Apache-2.0 | [pdfium/pdfium.txt](licencias/pdfium/pdfium.txt) | <https://pdfium.googlesource.com/pdfium> |
| qpdf | `qpdf/`: cifrado, limpieza y reescritura | Apache-2.0 | [qpdf.txt](licencias/qpdf.txt), [Apache-2.0.txt](licencias/Apache-2.0.txt) | <https://github.com/qpdf/qpdf> |
| OpenSSL | dentro de `qpdf/qpdf30.dll` | Apache-2.0 | [openssl.txt](licencias/openssl.txt) | <https://github.com/openssl/openssl> |
| Biblioteca de ejecución de GCC (libgcc, libstdc++) | `qpdf/` | GPL-3.0-or-later WITH GCC-exception-3.1 | [gcc-runtime.txt](licencias/gcc-runtime.txt) | <https://gcc.gnu.org> |
| mingw-w64 (winpthreads y biblioteca de ejecución) | `qpdf/` | MIT AND BSD-3-Clause | [mingw-w64.txt](licencias/mingw-w64.txt) | <https://www.mingw-w64.org> |
| Tesseract OCR y sus datos de idioma | `ocr/`: reconocer texto | Apache-2.0 | [Apache-2.0.txt](licencias/Apache-2.0.txt) | <https://github.com/tesseract-ocr/tesseract> |
| Leptonica | `ocr/` | BSD-2-Clause | [leptonica.txt](licencias/leptonica.txt) | <https://github.com/DanBloomberg/leptonica> |
| libjpeg-turbo | `ocr/` y dentro de `qpdf/qpdf30.dll` | IJG AND BSD-3-Clause AND Zlib | [libjpeg-turbo.txt](licencias/libjpeg-turbo.txt) | <https://github.com/libjpeg-turbo/libjpeg-turbo> |
| libpng | `ocr/` | libpng-2.0 | [libpng.txt](licencias/libpng.txt) | <https://github.com/pnggroup/libpng> |
| LibTIFF | `ocr/` | libtiff | [libtiff.txt](licencias/libtiff.txt) | <https://gitlab.com/libtiff/libtiff> |
| libwebp | `ocr/` | BSD-3-Clause | [libwebp.txt](licencias/libwebp.txt) | <https://github.com/webmproject/libwebp> |
| GIFLIB | `ocr/` | MIT | [giflib.txt](licencias/giflib.txt) | <https://giflib.sourceforge.net> |
| OpenJPEG | `ocr/` | BSD-2-Clause | [openjpeg.txt](licencias/openjpeg.txt) | <https://github.com/uclouvain/openjpeg> |
| LERC | `ocr/` | Apache-2.0 | [lerc.txt](licencias/lerc.txt) | <https://github.com/Esri/lerc> |
| zlib | `ocr/` y dentro de `qpdf/qpdf30.dll` | Zlib | [zlib.txt](licencias/zlib.txt) | <https://github.com/madler/zlib> |
| XZ Utils (liblzma) | `ocr/` | 0BSD | [xz.txt](licencias/xz.txt) | <https://github.com/tukaani-project/xz> |
| Zstandard | `ocr/` | BSD-3-Clause | [zstd.txt](licencias/zstd.txt) | <https://github.com/facebook/zstd> |
| libdeflate | `ocr/` | MIT | [libdeflate.txt](licencias/libdeflate.txt) | <https://github.com/ebiggers/libdeflate> |
| libc++ (LLVM) | `ocr/` | Apache-2.0 WITH LLVM-exception | [libcxx.txt](licencias/libcxx.txt) | <https://github.com/llvm/llvm-project> |
| bergamot-translator (Mozilla) | `traductor/`: motor y modelos inglés ↔ español | MPL-2.0 | [MPL-2.0.txt](licencias/MPL-2.0.txt) | <https://github.com/mozilla/translations> |
| Marian | dentro de `traductor/thorbergamot.dll` | MIT | [traductor/marian.txt](licencias/traductor/marian.txt) | <https://github.com/marian-nmt/marian-dev> |
| Eigen | dentro de `traductor/thorbergamot.dll` | MPL-2.0 | [traductor/eigen.txt](licencias/traductor/eigen.txt), [MPL-2.0.txt](licencias/MPL-2.0.txt) | <https://github.com/abhi-agg/eigen-git-mirror> |
| SentencePiece | dentro de `traductor/thorbergamot.dll` | Apache-2.0 AND BSD-3-Clause AND MIT | [traductor/sentencepiece.txt](licencias/traductor/sentencepiece.txt) | <https://github.com/browsermt/sentencepiece> |
| ssplit-cpp | dentro de `traductor/thorbergamot.dll` | Apache-2.0 | [traductor/ssplit-cpp.txt](licencias/traductor/ssplit-cpp.txt), [Apache-2.0.txt](licencias/Apache-2.0.txt) | <https://github.com/browsermt/ssplit-cpp> |
| PCRE2 | dentro de `traductor/thorbergamot.dll` | BSD-3-Clause WITH PCRE2-exception | [traductor/pcre2.txt](licencias/traductor/pcre2.txt) | <https://github.com/PCRE2Project/pcre2> |
| intgemm | dentro de `traductor/thorbergamot.dll` | MIT | [traductor/intgemm.txt](licencias/traductor/intgemm.txt) | <https://github.com/kpu/intgemm> |
| ONNX.js | dentro de `traductor/thorbergamot.dll` | MIT | [traductor/onnxjs.txt](licencias/traductor/onnxjs.txt) | <https://github.com/browsermt/onnxjs> |
| Otras bibliotecas del traductor | dentro de `traductor/thorbergamot.dll` | MIT AND BSD-2-Clause AND BSD-3-Clause AND BSL-1.0 AND Zlib AND Apache-2.0 | [traductor/otros.txt](licencias/traductor/otros.txt) | <https://github.com/mozilla/translations> |
| Sustitutos de libcurl y libarchive (THOR PDF) | `ocr/` | Apache-2.0 | [Apache-2.0.txt](licencias/Apache-2.0.txt) | Propio de THOR PDF |

**PDFium** incluye otras bibliotecas (FreeType, HarfBuzz, ICU, Little CMS, OpenJPEG, libjpeg-turbo, libyuv, Brotli, zlib, Abseil, AGG y otras): sus textos están en `licencias/pdfium`, tal como vienen en su paquete.
`rust-library.html` nombra además piezas que Rust usa solo para compilarse o en otros sistemas, como `gmp-mpfr-sys` (LGPL) y `r-efi`: en la DLL que se distribuye no hay rastro de ellas. Se usa la
compilación sin V8 ni XFA de [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) (MIT, `LICENSE-pdfium.txt`).

**.NET** es MIT, salvo unos archivos de Windows que Microsoft permite distribuir con los programas bajo sus propios términos: `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll` y
`wpfgfx_cor3.dll` ([.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm)) y `D3DCompiler_47_cor3.dll` ([Windows SDK](https://learn.microsoft.com/legal/windows-sdk/license)).

**«Otras bibliotecas del traductor»:** CLI11, cnpy, mio, pathie-cpp, phf, spdlog, yaml-cpp, zstr, simd_utils, ruy, umHalf, sse_mathfun, avx_mathfun y ThreadPool.

**libjpeg-turbo:** este programa se basa en parte en el trabajo del Independent JPEG Group.

**Sustitutos:** `ocr/libcurl-4.dll` y `ocr/libarchive-13.dll` no son esas bibliotecas, sino reemplazos mínimos propios, sin código de red.

<a id="source-code"></a>

## Código fuente · Source code

**Traductor (MPL-2.0).** El motor es bergamot-translator, de Mozilla, y los modelos inglés ↔ español son los de Firefox Translations. Su código fuente está disponible sin costo:

- Motor: <https://github.com/mozilla/translations/tree/69c16b73f5e907466799d79e14b8df2241479c41/inference>, con los submódulos de ese *commit*. Los archivos de los modelos se distribuyen sin cambios.
- Eigen: <https://github.com/abhi-agg/eigen-git-mirror/tree/fff37f4ca0397af9ed7e04f3bd6b893a1ea2b08e>, sin cambios.
- Se modificaron dos archivos de Mozilla, solo para compilarlo como biblioteca de Windows. Estos cambios también son MPL-2.0:
  - `inference/3rd_party/CMakeLists.txt`: se agrega al comienzo la línea `add_compile_definitions(PCRE2_STATIC)`.
  - `inference/CMakeLists.txt`: se agrega al final la línea `add_subdirectory(thor)`, la carpeta con el código propio de THOR PDF que lo llama.
- Desde la 1.3.10 se modifica un archivo de **ssplit-cpp** (Apache-2.0), `cmake/FindPCRE2.cmake`: descarga [PCRE2 10.50](https://github.com/PCRE2Project/pcre2/releases/tag/pcre2-10.50) en vez de la 10.39, desde el sitio actual
  de ese proyecto, comprueba su SHA-256 y no compila sus programas de prueba. El código de ssplit-cpp y el de PCRE2 no se modifican.

**Biblioteca de ejecución de GCC.** `libgcc_s_seh-1.dll` y `libstdc++-6.dll` son GPL-3.0 con la excepción que permite usarlas en programas con cualquier licencia. Vienen sin cambios en el paquete
oficial de [qpdf 12.4.4](https://github.com/qpdf/qpdf/releases/tag/v12.4.4), compiladas por MSYS2. Fuentes: [GCC 16.2.0](https://github.com/gcc-mirror/gcc/tree/releases/gcc-16.2.0) y la
[receta y los parches de MSYS2](https://github.com/msys2/MINGW-packages/tree/3186f1cf1e3a0d399f47af6e61fe90b51c143399/mingw-w64-gcc).

## Versiones anteriores · Earlier versions

El motor, los modelos y las modificaciones del traductor son los mismos en todas las versiones desde la 0.4.0 hasta la 1.3.9, con PCRE2 10.39. Desde la 1.3.10 solo cambia lo indicado arriba. Algunas versiones anteriores a la 1.3.5 incluían además, en la carpeta `ocr`, las bibliotecas de abajo: DLL
separadas y sin cambios, tomadas del instalador oficial de [Tesseract 5.5.3](https://github.com/tesseract-ocr/tesseract/releases/tag/5.5.3). **Las versiones actuales no las incluyen.**

| Biblioteca | Versiones de THOR PDF | Licencia | Código fuente |
| --- | --- | --- | --- |
| JBIG-KIT 2.1 (`libjbig-0.dll`) | 0.4.0 a 1.3.0 | [GPL-2.0-or-later](licencias/anteriores/GPL-2.0.txt) | [jbigkit-2.1](http://archive.ubuntu.com/ubuntu/pool/main/j/jbigkit/jbigkit_2.1.orig.tar.gz) (copia de Ubuntu) · [página oficial](https://www.cl.cam.ac.uk/~mgk25/jbigkit/) |
| libiconv 1.19 (`libiconv-2.dll`) | 0.4.0 a 1.1.0 | [LGPL-2.1-or-later](licencias/anteriores/LGPL-2.1.txt) | [libiconv-1.19](https://github.com/winlibs/libiconv/tree/libiconv-1.19) (copia) · [página oficial](https://ftp.gnu.org/gnu/libiconv/) |
| gettext 1.0 (`libintl-8.dll`) | 0.4.0 a 1.1.0 | [LGPL-2.1-or-later](licencias/anteriores/LGPL-2.1.txt) | [gettext-1.0](https://github.com/autotools-mirror/gettext/tree/v1.0) (copia) · [página oficial](https://ftp.gnu.org/gnu/gettext/) |
| libidn2 2.3.8 (`libidn2-0.dll`) | 0.4.0 a 1.1.0 | [LGPL-3.0-or-later](licencias/anteriores/LGPL-3.0.txt) o GPL-2.0-or-later | [libidn2-2.3.8](https://github.com/libidn/libidn2/tree/v2.3.8) · [página oficial](https://ftp.gnu.org/gnu/libidn/) |
| libunistring 1.4.2 (`libunistring-5.dll`) | 0.4.0 a 1.1.0 | [LGPL-3.0-or-later](licencias/anteriores/LGPL-3.0.txt) o GPL-2.0-or-later | [libunistring-1.4.2](http://archive.ubuntu.com/ubuntu/pool/main/libu/libunistring/libunistring_1.4.2.orig.tar.xz) (copia de Ubuntu) · [página oficial](https://ftp.gnu.org/gnu/libunistring/) |
| curl 8.21.0, libssh2 1.11.1, libarchive 3.8.8, libpsl 0.21.5, bzip2 1.0.8, lz4 1.10.0, Brotli, Expat 2.8.2 y libb2 | 0.4.0 a 1.1.0 | [MIT, BSD, CC0 y similares](licencias/anteriores/otras.txt) | No lo exigen |

*English: some versions before 1.3.5 also shipped the libraries above, as separate, unmodified DLLs from the official Tesseract 5.5.3 installer. Version 1.3.9 does not include them. The translation engine, models and
modifications are the same in every version since 0.4.0.*

Si alguno de estos enlaces dejara de funcionar, pídalo en [Soporte](https://github.com/franciscojfuentesa-coder/thor-pdf-public/blob/main/SUPPORT.md).

*English: the translator engine is Mozilla’s bergamot-translator (MPL-2.0). Its source code is available free of charge at the commit linked above, as are Eigen’s sources. Two Mozilla build files were modified by
adding one line each, as shown; those changes are also under MPL-2.0. The translation models are Mozilla’s, unmodified. The GCC runtime libraries are GPL-3.0 with the GCC Runtime Library Exception, unmodified from
the official qpdf package. If a link stops working, please contact Support.*
