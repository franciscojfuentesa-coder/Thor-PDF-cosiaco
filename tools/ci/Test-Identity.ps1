#Requires -Version 5.1
<#
.SYNOPSIS
  Comprueba que cada biblioteca nativa esté identificada, antes de compilar.

.DESCRIPTION
  Sin parámetros revisa native/identidad.json. Con -Native, además, las DLL recién descargadas en esa carpeta contra su versión y su SHA-256. La SBOM hace lo mismo al final con lo que
  se publica; hacerlo aquí evita descubrir a los veinte minutos que una biblioteca cambió.
#>
param([string]$Native)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $root 'native/Identidad.ps1')
$problems = [Collections.Generic.List[string]]::new()
foreach ($p in Test-IdentityList) { $problems.Add($p) }

# Los avisos y la identidad deben hablar de lo mismo: lo que licencias/componentes.json pone dentro de una DLL también se vigila.
$components = Get-Content (Join-Path $root 'licencias/componentes.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($c in $components | Where-Object { $_.dentro }) {
    if (-not @($identity.incluidas | Where-Object { $_.dentro -eq $c.dentro -and $_.componente -eq $c.nombre }).Count) { $problems.Add("$($c.nombre): está dentro de $($c.dentro) y falta en native/identidad.json") }
}
foreach ($e in $identity.incluidas | Where-Object { $_.componente }) {
    if (-not @($components | Where-Object { $_.nombre -eq $e.componente -and $_.dentro -eq $e.dentro }).Count) { $problems.Add("$($e.nombre): su componente, $($e.componente), no está en licencias/componentes.json") }
}

$checked = 0
if ($Native) {
    $folders = [ordered]@{ '' = 'pdfium/win-x64'; 'qpdf/' = 'qpdf/win-x64'; 'ocr/' = 'tesseract/win-x64'; 'traductor/' = 'bergamot/win-x64' }
    foreach ($prefix in $folders.Keys) {
        foreach ($f in Get-ChildItem (Join-Path $Native $folders[$prefix]) -Filter *.dll -File) {
            $relative = "$prefix$($f.Name)"
            # Las que Optimize-Ocr.ps1 quita o reemplaza después no se publican.
            if ($prefix -eq 'ocr/' -and -not @($identity.archivos | Where-Object { $_.archivo -eq $relative }).Count) { continue }
            try { [void](Get-NativeIdentity $relative $f.FullName); $checked++ } catch { $problems.Add($_.Exception.Message) }
        }
    }
    $files = @($identity.archivos).Count
    if (-not $problems.Count -and $checked -ne $files) { $problems.Add("se esperaban $files bibliotecas y hay $checked") }
}
if ($problems.Count) { throw "Bibliotecas nativas sin identificar bien:`n  $($problems -join "`n  ")" }
$all = @($identity.archivos) + @($identity.incluidas)
$automatic = @($all | Where-Object { $_.cpe }).Count
Write-Host "  Bibliotecas nativas: $(@($identity.archivos).Count), y $(@($identity.incluidas).Count) incluidas en ellas. Análisis automático: $automatic; revisión manual: $($all.Count - $automatic)$(if ($Native) { "; $checked DLL comprobadas" })."
