#Requires -Version 7
<#
.SYNOPSIS
  Fija la versión de PCRE2 con que se compila el traductor, y hace que se compruebe su SHA-256.

.DESCRIPTION
  ssplit-cpp separa el texto en frases con PCRE2 y trae escrita en su CMake una versión de 2021, que se descargaba sin comprobar. Aquí se cambia por la de
  native/bergamot/bergamot.lock.json, con su huella: si el archivo descargado no coincide, CMake se detiene. No se compilan sus programas de prueba, que THOR no usa.
  Cada cambio debe calzar una sola vez. Si Mozilla cambia ese archivo, esto falla en vez de seguir en silencio con la versión anterior.
#>
param([Parameter(Mandatory)] [string]$Inference)
$ErrorActionPreference = 'Stop'
$pcre2 = (Get-Content (Join-Path $PSScriptRoot 'bergamot.lock.json') -Raw | ConvertFrom-Json).pcre2
if ($pcre2.version -notmatch '^\d+\.\d+$' -or $pcre2.sha256 -notmatch '^[0-9a-f]{64}$') { throw 'bergamot.lock.json: falta la versión o el SHA-256 de PCRE2.' }

# Ruta completa: .NET no sigue la carpeta de PowerShell, y con una relativa leería un archivo y escribiría en otra parte.
$file = (Resolve-Path (Join-Path $Inference '3rd_party/ssplit-cpp/cmake/FindPCRE2.cmake')).Path
$text = Get-Content $file -Raw
$changes = [ordered]@{
    'set(PCRE2_VERSION "10.39")'      = "set(PCRE2_VERSION `"$($pcre2.version)`")"
    'github.com/PhilipHazel/pcre2/'   = 'github.com/PCRE2Project/pcre2/'
    "    URL `${PCRE2_URL}`n"         = "    URL `${PCRE2_URL}`n    URL_HASH SHA256=$($pcre2.sha256)`n"
    "    -DBUILD_SHARED_LIBS=OFF`n"   = "    -DBUILD_SHARED_LIBS=OFF`n    -DPCRE2_BUILD_TESTS=OFF`n    -DPCRE2_BUILD_PCRE2GREP=OFF`n"
}
$text = $text.Replace("`r`n", "`n")
foreach ($old in $changes.Keys) {
    $times = [regex]::Matches($text, [regex]::Escape($old)).Count
    if ($times -ne 1) { throw "FindPCRE2.cmake cambió: «$($old.Trim())» aparece $times veces y debía aparecer una. Revise native/bergamot/Set-Pcre2.ps1." }
    $text = $text.Replace($old, $changes[$old])
}
[IO.File]::WriteAllText($file, $text)
Write-Host "PCRE2 $($pcre2.version), con SHA-256 fijado."
