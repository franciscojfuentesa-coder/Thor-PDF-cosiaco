<#
.SYNOPSIS
  Ningún flujo de GitHub puede guardar un artefacto sin fecha de vencimiento: 7 días el portable, 3 los demás paquetes y 30 los registros.

.DESCRIPTION
  Sin «retention-days», GitHub los guarda 90 días. Así se juntaron 95 GB en tres semanas, con una cuota de 0,5 GB.
#>
param([string]$Carpeta = (Join-Path $PSScriptRoot '../../.github/workflows'))
$ErrorActionPreference = 'Stop'

$light = 'diagnostico', 'android-pruebas' # registros y resultados: pesan poco
$tested = 'thor-pdf-portable' # el que se prueba a mano: tres días no alcanzan
$problems = foreach ($file in Get-ChildItem $Carpeta -File | Where-Object { $_.Extension -in '.yml', '.yaml' }) {
    $lines = [IO.File]::ReadAllLines($file.FullName)
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -notmatch '^(\s*)(-\s+)?uses:\s*[''"]?actions/upload-artifact') { continue }
        # El paso termina donde empieza otro elemento de la misma lista, o donde la sangría vuelve atrás.
        $indent = if ($Matches[2]) { $Matches[1].Length } else { $Matches[1].Length - 2 }
        $name = ''; $days = $null
        for ($j = $i + 1; $j -lt $lines.Count; $j++) {
            if ($lines[$j] -match '^\s*(#.*)?$') { continue }
            if (($lines[$j] -replace '\S.*$', '').Length -le $indent) { break }
            if ($lines[$j] -match '^\s*name:\s*(\S+)') { $name = $Matches[1] }
            if ($lines[$j] -match '^\s*retention-days:\s*(\d+)\s*(#.*)?$') { $days = [int]$Matches[1] }
        }
        $limit = if ($light | Where-Object { $name.StartsWith($_) }) { 30 } elseif ($name -eq $tested) { 7 } else { 3 }
        if (-not $days -or $days -gt $limit) { "$($file.Name), línea $($i + 1): «$name» $(if ($days) { "se guardaría $days días" } else { 'no dice cuántos días se guarda' }); el máximo es $limit." }
    }
}
if ($problems) { throw "Artefactos sin vencimiento corto:`n$($problems -join "`n")" }
Write-Host '  Todos los artefactos tienen un vencimiento corto.'
