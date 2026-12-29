#Requires -Version 5.1
<#
.SYNOPSIS
  Escribe qué bibliotecas nativas pudo revisar Grype, cuáles no y qué encontró.

.DESCRIPTION
  «Sin vulnerabilidades» no dice nada si la mitad de las bibliotecas no se podía buscar: así se leyó el resultado hasta la 1.3.9. Aquí el resultado va siempre junto a su cobertura,
  y lo que no se pudo revisar se nombra con su motivo. Solo informa: lo que detiene la compilación es el paso de Grype de ci.yml.
  Las SBOM anteriores no dicen qué se revisa. En ellas vale solo un nombre CPE que exista en la base NVD (los de native/identidad.json); el resto cuenta como no revisado.
#>
param(
    [Parameter(Mandatory)] [string]$Sbom,
    [string]$Grype,
    [bool]$Completed = $true
)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'native/Identidad.ps1')
$known = @(@($identity.archivos) + @($identity.incluidas) | ForEach-Object { $_.cpe } | Where-Object { $_ } | Select-Object -Unique)
$bom = Get-Content $Sbom -Raw -Encoding UTF8 | ConvertFrom-Json

$rows = foreach ($c in $bom.components | Where-Object { $_.'bom-ref' -match '^(native|dentro):' -and $_.group -ne 'thor-pdf (sustituto)' }) {
    $properties = @{}
    foreach ($p in $c.properties) { $properties[$p.name] = $p.value }
    $automatic = $c.cpe -and ($c.cpe -split ':')[3..4] -join ':' -in $known
    $reason = if ($properties['thor:motivo']) { $properties['thor:motivo'] } elseif ($c.cpe) { 'Se buscó con un nombre que la base NVD no usa' } elseif (-not $c.version) { 'Versión desconocida' } else { 'Sin nombre para buscarla' }
    [pscustomobject]@{ Nombre = $c.name; Dentro = $properties['thor:incluido-en']; Version = $c.version; Automatico = [bool]$automatic; Motivo = $reason }
}
$rows = @($rows)
$count = { param($set) $set = @($set | Where-Object { $_ }); "$(@($set).Count) | $(@($set | Where-Object { $_.Version }).Count) | $(@($set | Where-Object { $_.Automatico }).Count) | $(@($set | Where-Object { -not $_.Automatico }).Count)" }
$manual = @($rows | Where-Object { -not $_.Automatico })

'### Cobertura del análisis de vulnerabilidades'
''
'| | Total | Con versión identificada | Análisis automático | Revisión manual |'
'|---|---|---|---|---|'
"| Bibliotecas nativas (archivos) | $(& $count ($rows | Where-Object { -not $_.Dentro })) |"
"| Incluidas dentro de otras | $(& $count ($rows | Where-Object { $_.Dentro })) |"
''
if ($manual.Count) {
    '**Requieren revisión manual.** Que no aparezcan abajo no significa que sean seguras:'
    ''
    foreach ($m in $manual) { "- $($m.Nombre)$(if ($m.Dentro) { " (en ``$($m.Dentro)``)" })$(if ($m.Version) { " $($m.Version)" }): $($m.Motivo)." }
    ''
}
'### Avisos encontrados (Grype)'
''
$report = if ($Grype -and (Test-Path $Grype)) { (Get-Content $Grype -Raw -Encoding UTF8) } else { $null }
if (-not $Completed -or -not $Grype -or -not (Test-Path $Grype)) { '**El análisis no se completó: no hay resultado.** No equivale a «sin vulnerabilidades».' }
elseif ("$report".Trim() -and $report -notmatch '^\s*No vulnerabilities found\s*$') { '```'; $report.TrimEnd(); '```' }
else { "Ninguno en los $($rows.Count - $manual.Count) componentes nativos con análisis automático ni en los paquetes de .NET. Los $($manual.Count) de la lista anterior no se revisaron." }
