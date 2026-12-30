<#
.SYNOPSIS
  Compara el inicio y el tamaño, o con -Idle el reposo, de dos versiones ya compiladas (build.ps1 -Fase Compilar), en la misma máquina. Lo usa el trabajo «medir» de ci.yml.
.DESCRIPTION
  Publica el portable de cada una, genera dos PDF ficticios de 100 páginas y deja el resultado en -Out, que resume resumen.py. El método, en arranque.ps1.
#>
param([System.Collections.IDictionary]$Variants, [string]$Work, [string]$Out, [int]$Rounds = 9, [switch]$Idle)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Work | Out-Null
$portables = [ordered]@{}
foreach ($name in $Variants.Keys) {
    $root = (Resolve-Path $Variants[$name]).Path
    & (Join-Path $root 'build.ps1') -Fase Publicar
    if ($LASTEXITCODE) { throw "No se publicó: $root" }
    $folder = Get-ChildItem (Join-Path $root 'artifacts') -Directory -Filter 'THOR-PDF-*-portable' | Select-Object -First 1
    if (-not $folder) { throw "Sin portable: $root" }
    $files = Get-ChildItem $folder.FullName -Recurse -File | Measure-Object Length -Sum
    Write-Host ("[MEDICION] {0}: {1:N1} MB en {2} archivos" -f $name, ($files.Sum / 1MB), $files.Count)
    $portables[$name] = $folder.FullName
}

$last = (Resolve-Path @($Variants.Values)[-1]).Path
$tests = Join-Path $last 'tests\ThorPdf.App.Tests'
foreach ($file in 'LargeDocumentMeasure.cs', 'ViewerMeasure.cs') { Copy-Item (Join-Path $PSScriptRoot $file) (Join-Path $tests $file) }
dotnet build $tests -c Release -v quiet -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'No compilaron las pruebas.' }
$env:THOR_GENERAR = $Work
foreach ($document in 'inicio-mixto-100', 'segundo-texto-100') {
    $env:THOR_DOCUMENTO = $document
    dotnet test $tests -c Release --no-build --filter 'FullyQualifiedName=ThorPdf.App.Tests.ViewerMeasure.GeneratePages' | Out-Host
    if (-not (Test-Path (Join-Path $Work "$document.pdf"))) { throw "No se generó $document" }
}
Remove-Item env:THOR_GENERAR, env:THOR_DOCUMENTO

if ($Idle) {
    & (Join-Path $PSScriptRoot 'reposo.ps1') -Variants $portables -Pdf (Join-Path $Work 'inicio-mixto-100.pdf') -Out $Out
    return
}

$hook = Join-Path $Work 'arranque'
dotnet build (Join-Path $PSScriptRoot 'arranque') -c Release -o $hook -v quiet -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'No compiló el medidor de arranque.' }
& (Join-Path $PSScriptRoot 'arranque.ps1') -Variants $portables -Hook (Join-Path $hook 'arranque.dll') -Pdf (Join-Path $Work 'inicio-mixto-100.pdf') -Second (Join-Path $Work 'segundo-texto-100.pdf') -Out $Out -Rounds $Rounds
