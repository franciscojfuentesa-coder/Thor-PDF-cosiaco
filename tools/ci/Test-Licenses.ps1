#Requires -Version 5.1
<#
.SYNOPSIS
  Comprueba que todo lo ajeno que se distribuye lleve su aviso y el texto de su licencia.

.DESCRIPTION
  licencias/componentes.json dice qué archivos son de quién. Sin -PublishDir se mira el repositorio: que los textos existan y que THIRD-PARTY-NOTICES.md nombre
  a cada componente. Con -PublishDir, además, que cada DLL nativa publicada tenga dueño y que los textos hayan quedado en el paquete: así una biblioteca nueva
  no se puede distribuir sin su licencia.
#>
param([string]$PublishDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$components = Get-Content (Join-Path $root 'licencias/componentes.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$notices = Get-Content (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Raw -Encoding UTF8
$problems = [Collections.Generic.List[string]]::new()

$folders = @(Join-Path $root 'licencias')
if ($PublishDir) { $folders += Join-Path $PublishDir 'licencias' }
foreach ($c in $components) {
    if (-not $c.licencia -or -not $c.origen -or -not $c.textos) { $problems.Add("$($c.nombre): falta su licencia, su origen o su texto") }
    if (-not $notices.Contains($c.nombre)) { $problems.Add("$($c.nombre): no está en THIRD-PARTY-NOTICES.md") }
    foreach ($folder in $folders) {
        foreach ($text in $c.textos) {
            $file = Join-Path $folder $text
            if (-not (Test-Path $file) -or (Get-Item $file).Length -lt 500) { $problems.Add("$($c.nombre): falta $file") }
        }
    }
}

if ($PublishDir) {
    $PublishDir = (Resolve-Path $PublishDir).Path
    $native = @(Get-ChildItem $PublishDir -Filter 'pdfium*.dll' -File)
    foreach ($folder in 'qpdf', 'ocr', 'traductor') { $native += @(Get-ChildItem (Join-Path $PublishDir $folder) -Filter '*.dll' -File) }
    foreach ($f in $native) {
        $relative = $f.FullName.Substring($PublishDir.Length).TrimStart('\', '/') -replace '\\', '/'
        $owners = @($components | Where-Object { @($_.archivos | Where-Object { $_ -and $relative -match $_ }).Count })
        if ($owners.Count -ne 1) { $problems.Add("${relative}: debe tener un componente en licencias/componentes.json y tiene $($owners.Count)") }
    }
}

if ($problems.Count) { throw "Licencias de terceros incompletas:`n  $($problems -join "`n  ")" }
Write-Host "  Licencias de terceros: $($components.Count) componentes con su aviso y su texto$(if ($PublishDir) { "; $($native.Count) DLL nativas revisadas" })."
