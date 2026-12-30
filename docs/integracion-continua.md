# Compilación y pruebas en GitHub

**La idea:** se ejecuta lo mismo de siempre, pero primero lo que tiene más probabilidad de fallar. Las fases cambian el orden, nunca qué se prueba.

## Las cuatro fases

Cada una empieza solo si la anterior terminó bien.

| Fase | Qué hace | `build.ps1 -Fase` |
|---|---|---|
| 1. Inicial | Número de versión y del MSIX, motores con su SHA-256 y su versión, paquetes, vulnerabilidades de NuGet y compilación | `Compilar` |
| 2. Prioritarias | Las pruebas elegidas, por grupos. Se detiene en la primera que falle | `Prioritarias` |
| 3. Regresión | **La suite completa, siempre entera** | `Regresion` |
| 4. Seguridad y paquetes | SBOM, Grype, ZIP, MSIX y comprobación de lo que se entrega | `Publicar`, análisis y `Empaquetar` |

Sin `-Fase`, `build.ps1` hace todo en orden, en cualquier equipo con Windows. Grype es lo único que solo corre en GitHub.

## Cómo se eligen las prioritarias

Lo hace `tools/ci/Select-PriorityTests.ps1`, solo, en unos segundos:

| Orden | Grupo | De dónde sale |
|---|---|---|
| 1 | Las que fallaron la última vez | Historial de ejecuciones |
| 2 | Las nuevas de la versión | Git: no estaban en la versión anterior |
| 3 | Las de errores corregidos hace poco | Historial, y `tests/prioridad.json` |
| 4 | Las que a veces fallan | Historial, y `tests/prioridad.json` |
| 5 | Las relacionadas con lo que cambió | Git: clases de prueba que nombran lo que se tocó en `src/` |

- Ninguna se repite dentro de la fase.
- Hay un tiempo previsto: 4 minutos en total, y 45 segundos para las relacionadas. Lo que no cabe espera a la suite completa. Lo que falló la última vez y lo anotado a mano van siempre.
- **`tests/prioridad.json`** es corto a propósito: solo lo que ni el historial ni git pueden saber. Si nombra una prueba que ya no existe, la compilación se detiene. Con `"tipo": "relacionada"` se adelantan las que cubren un motor nativo recién cambiado, porque git no ve esa relación: se quitan al cerrar la versión.
- **El historial** guarda, por prueba, cuánto tarda y cómo le fue en las últimas ejecuciones. Vive en la caché de GitHub. Si se pierde o se daña, solo cambia el orden.

## Qué queda de cada ejecución

En el resumen de la página de GitHub, falle o no: tiempo de cada fase y total, tiempo hasta el primer fallo, pruebas ejecutadas, aprobadas y fallidas, y la comparación con la última completa. Si algo falló, la prueba y el motivo aparecen además como anotación.

| Artefacto | Cuándo | Días |
|---|---|---|
| `diagnostico`: registros, resultados de las pruebas, tiempos y mediciones | Siempre | 30 |
| `thor-pdf-portable` | Solo si se pide, y si todo terminó bien | 3 |
| `thor-pdf-msix-prueba` | Solo si se pide, y si todo terminó bien | 3 |

## Paquetes y almacenamiento

En un repositorio público, los ejecutores estándar de GitHub y sus archivos no se cobran. Igual se guarda lo mínimo: un paquete completo pesa cientos de MB, y el uso excesivo puede llevar a GitHub a limitar la cuenta.

Los paquetes **se generan y se comprueban siempre**; lo que se elige es cuáles se guardan. No cambia ninguna prueba.

**A mano:** Actions › CI › «Run workflow», elegir la rama y el paquete. **En un pull request propio:** una marca en el mensaje del último commit.

| Lista | Marca | Guarda |
|---|---|---|
| `portable` | `[paquete portable]` | ZIP, SHA-256, SBOM y licencias |
| `prueba` | `[paquete prueba]` | MSIX firmados con un certificado de prueba, solo para Windows Sandbox. Traen dos números, para probar la actualización |
| `todos` | `[paquete todos]` | Los dos |

- **Una palabra mal escrita** detiene la compilación al comienzo.
- **Los MSIX llevan una identidad de prueba.** El certificado se crea en cada compilación y su clave se descarta. No sirven para la Store ni reemplazan a la versión instalada desde ella.
- **Pull request ajeno:** no puede dejar paquetes, aunque lleve la marca.
- **Dependabot:** sus propuestas no se compilan solas, porque las rehace todas cada vez que cambia `main`. Se compilan a pedido, eligiendo su rama, y ninguna se incorpora sin eso.
- **Al pedir un paquete**, primero se sube uno de pocos bytes: si GitHub lo rechaza, la compilación se detiene en el primer minuto.
- **Artefacto nuevo:** debe llevar `retention-days`, de 3 días o menos si es un paquete (7 el portable, que se prueba a mano), y 30 si son registros. Sin eso, la compilación se detiene.
- **Los registros y los artefactos son públicos:** cualquiera con cuenta en GitHub puede verlos mientras existan. No escribir en ellos nada que no deba verse.

## Qué inicia una compilación

| Evento | Qué ocurre |
|---|---|
| Subir a una rama sin pull request | Solo la revisión de contenido público, menos de un minuto |
| Pull request, o cambio en `main` | Compilación completa. Si solo cambia documentación, no |
| «Run workflow» | Compilación completa, con el paquete elegido |
| `[skip ci]` en el último commit | Nada |
| Lunes | Vigilancia de vulnerabilidades y versiones nuevas, sin compilar |

El traductor tarda unos 20 minutos en compilarse y se guarda en caché mientras no cambien sus fuentes. Se guarda al terminar la fase 1: si después falla una prueba, no hay que compilarlo de nuevo. La caché de una rama no sirve en `main`. Si pasa una semana sin compilar, GitHub la borra. `bergamot.yml` es solo para diagnosticar a mano.

## Seguridad de los flujos

- Permiso de solo lectura en todos, sin credenciales guardadas y sin acceso a otros repositorios. Lo exige `tools/ci/Test-Publication.ps1`.
- No se usa `pull_request_target`: el código de una propuesta ajena nunca corre con más permisos.
- Acciones fijadas por hash de commit y ejecutores estándar (`windows-latest`, `ubuntu-latest`).
- Aquí no se crean versiones publicadas (*releases*).

## Reglas

1. La suite completa se ejecuta siempre entera antes de entregar un paquete. Pasar las prioritarias no basta: hay defectos que solo aparecen en la ejecución completa.
2. No se repite una prueba para que pase. Si a veces falla, tiene una causa: buscarla.
3. No se quita, salta ni debilita una prueba para llegar antes.
4. Al corregir un error, su prueba nueva queda primero sola. Anotarla en `tests/prioridad.json` solo si la prueba ya existía.
5. Un control de seguridad que no se pudo ejecutar cuenta como fallo.

## Lo que se evaluó

| Idea | Decisión |
|---|---|
| Guardar las descargas de los motores | **Sí.** Cada archivo se vuelve a comparar con su SHA-256 al sacarlo de la caché (`native/Descargar.ps1`). Ahorra unos segundos; lo que evita es que un corte de otro servidor haga fallar todo, como pasó dos veces |
| Guardar los paquetes de NuGet | No. Restaurarlos tarda 15 segundos, y traer la caché, algo parecido |
| Reutilizar lo compilado | **Sí.** Se compila una vez; las pruebas y las fases siguientes usan esos archivos |
| Los tres proyectos de prueba a la vez | No, desde la 1.4.2. Con las del motor al mismo tiempo, una prueba de la ventana agotó sus 20 segundos al abrir un PDF; sola, y con el procesador ocupado al doble, abrirlo toma menos de uno. Ahora van la lógica, el motor y, al final, la ventana. Cuesta unos minutos más |
| Las pruebas de la ventana a la vez | No. Comparten escritorio, foco, ratón y teclado |
| Repartir las de la ventana en varias máquinas | No. Desaparecerían justo los defectos que solo se ven en la ejecución completa, como el de los temporizadores de la beta.8 |
| Empaquetar mientras se prueba | No. Quita procesador a las pruebas y altera las mediciones |
| Detener la suite completa en su primer fallo | No. Un segundo fallo costaría otra vuelta entera. El primero ya se buscó en la fase 2 |

## Archivos

| | |
|---|---|
| `.github/workflows/ci.yml` | Las fases, la caché y los artefactos |
| `build.ps1` | El trabajo de cada fase |
| `tools/ci/Select-PriorityTests.ps1` | Elige las prioritarias |
| `tools/ci/Write-Report.ps1` | Resumen, anotaciones e historial |
| `tools/ci/Test-Package.ps1` | Comprueba el ZIP: huella, contenido y versión. Abre un PDF ficticio con el programa que lleva adentro |
| `tools/ci/Test-Identity.ps1` | Exige saber qué versión es cada biblioteca nativa |
| `tools/ci/Write-Coverage.ps1` | Qué bibliotecas revisó el análisis de vulnerabilidades y cuáles no |
| `tools/ci/Watch-Pdfium.ps1` | Avisos de Chrome que nombran a PDFium |
| `tools/ci/Select-Packages.ps1` | Decide qué paquetes se guardan |
| `tools/ci/Test-PublicContent.ps1` | Que no entre nada que no deba ser público. Conviene ejecutarlo antes de subir |
| `tools/ci/Test-Publication.ps1` | Que ningún flujo pueda escribir ni publicar |
| `tools/ci/Test-Retention.ps1` | Exige un vencimiento corto en cada artefacto |
| `tools/ci/revisar-almacenamiento.sh` | Suma lo guardado y avisa. Se puede ejecutar a mano |
| `tests/prioridad.json` | Lo anotado a mano |

**Lo que cuesta:** una compilación sin fallos tarda unos 5 minutos más, los de la fase 2. A cambio, un fallo entre las prioritarias se sabe en 2 o 3 minutos, y no en 20 o más.

Una compilación no sirve para comparar velocidad con otra: la máquina de GitHub cambia, y la misma prueba puede tardar casi el doble. Para eso, las dos versiones en la misma máquina, alternadas.
