# Deja en el registro las imágenes de la interfaz que guardan las pruebas, para revisarlas sin descargar nada: tools/desarrollo/esperar-ci.sh las vuelve a armar. Solo a pedido («vistas» en
# «Run workflow») y con PDF ficticios. No forma parte de ninguna comprobación.
# -Names: comodines separados por espacios, como «comparador* menu*».
param([Parameter(Mandatory)][string]$Names, [string]$Folder = (Join-Path $PSScriptRoot '../../artifacts/mediciones/vistas'), [int]$MaxBytes = 6MB)
$ErrorActionPreference = 'Stop'
$patterns = $Names -split '\s+' | Where-Object { $_ }
$left = $MaxBytes
foreach ($file in Get-ChildItem $Folder -Filter *.png -ErrorAction SilentlyContinue | Sort-Object Name) {
    if (-not ($patterns | Where-Object { $file.BaseName -like $_ })) { continue }
    if ($file.Length -gt $left) { Write-Host "[VISTAS] $($file.Name) no cabe: $([Math]::Round($file.Length / 1KB)) KB"; continue }
    $left -= $file.Length
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file.FullName))
    for ($k = 0; $k -lt $text.Length; $k += 4000) { Write-Host "[VISTA] $($file.Name) $($text.Substring($k, [Math]::Min(4000, $text.Length - $k)))" }
}
