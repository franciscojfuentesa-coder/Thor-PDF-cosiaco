#Requires -Version 5.1
<#
.SYNOPSIS
  Busca avisos de seguridad de PDFium que todavía no se hayan comparado con la versión que usa THOR.

.DESCRIPTION
  PDFium no tiene avisos propios: van con los de Chrome, y buscarlo por su nombre no da nada. Además su número no sirve para comparar, porque una corrección puede llegar a una rama
  antigua de Chrome después de que se compilara una más nueva. Por eso se pregunta por la última versión de Chrome ya comprobada a mano («chromeRevisado», en pdfium.lock.json) y se
  muestran los avisos posteriores que nombran a PDFium. Se usa en dos pasos: -Prepare escribe la lista para Grype y -Report lee su respuesta. Solo informa.
#>
param([string]$Prepare, [string]$Report)
$ErrorActionPreference = 'Stop'
$lock = Get-Content (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'native/pdfium/pdfium.lock.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($lock.chromeRevisado -notmatch '^\d+(\.\d+){3}$') { throw 'pdfium.lock.json: falta «chromeRevisado», la última versión de Chrome cuyas correcciones de PDFium se comprobaron.' }

if ($Prepare) {
    [ordered]@{
        bomFormat = 'CycloneDX'; specVersion = '1.5'; version = 1
        components = @([ordered]@{ type = 'application'; 'bom-ref' = 'chrome'; name = 'chrome'; version = $lock.chromeRevisado; cpe = "cpe:2.3:a:google:chrome:$($lock.chromeRevisado):*:*:*:*:*:*:*" })
    } | ConvertTo-Json -Depth 5 | Set-Content $Prepare -Encoding utf8
    return
}

'### PDFium: avisos de Chrome posteriores a la última revisión'
''
$result = $null
if ($Report -and (Test-Path $Report)) { try { $result = Get-Content $Report -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $result = $null } }
if (-not $result -or $result.PSObject.Properties.Name -notcontains 'matches') { '**No se pudo consultar: no hay resultado.** Revíselo a mano en chromereleases.googleblog.com.'; return }
$rows = @(foreach ($m in $result.matches) {
    $text = @($m.vulnerability.description) + @($m.relatedVulnerabilities | ForEach-Object { $_.description }) | Where-Object { $_ } | Select-Object -First 1
    [pscustomobject]@{ Id = $m.vulnerability.id; Gravedad = $m.vulnerability.severity; Corregido = $m.vulnerability.fix.versions -join ', '; Texto = "$text" }
})
$blind = @($rows | Where-Object { -not $_.Texto })
$pdfium = @($rows | Where-Object { $_.Texto -match 'pdfium' } | Sort-Object Id -Unique)
if ($pdfium.Count) {
    "Hay **$($pdfium.Count)** por comparar con $($lock.tag). Si la corrección ya está en ese código, suba «chromeRevisado» en ``native/pdfium/pdfium.lock.json``; si no, actualice PDFium."
    ''
    '| Aviso | Gravedad | Corregido en Chrome | Qué es |'
    '|---|---|---|---|'
    foreach ($p in $pdfium) { "| $($p.Id) | $($p.Gravedad) | $($p.Corregido) | $((($p.Texto -replace '\s+', ' ') -replace '\|', '/')) |" }
}
else { "Ninguno después de Chrome $($lock.chromeRevisado), entre $($rows.Count) avisos de Chrome consultados. PDFium en uso: $($lock.tag)." }
''
'Un aviso recién publicado puede tardar un par de semanas en aparecer aquí: antes de publicar una versión, mire también las notas de Chrome.'
if ($blind.Count) { ''; "Sin descripción, por lo que hay que mirarlos a mano: $(($blind.Id | Select-Object -Unique) -join ', ')." }
