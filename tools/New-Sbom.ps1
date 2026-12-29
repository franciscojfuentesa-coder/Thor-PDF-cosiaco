#Requires -Version 5.1
<#
.SYNOPSIS
  Genera la SBOM (CycloneDX 1.5, JSON) de la versión portable de THOR PDF a partir de lo que realmente se publica.

.DESCRIPTION
  Inventario sin herramientas externas:
  - cada DLL nativa (PDFium, qpdf y sus bibliotecas, Tesseract y sus bibliotecas, el traductor) y lo que lleva
    compilado dentro, con su versión y SHA-256, y su CPE para que Grype las cruce con la base NVD. Las que no se
    pueden cruzar lo dicen, con el motivo;
  - los paquetes de ejecución de .NET incluidos (según ThorPdf.deps.json) como paquetes NuGet;
  - los datos de idioma del OCR y los modelos del traductor, con su SHA-256 fijado.
  La SBOM no contiene datos del usuario ni rutas del equipo de compilación.

.EXAMPLE
  ./tools/New-Sbom.ps1 -PublishDir artifacts/THOR-PDF-x-win-x64-portable -Version 0.4.0 -Output artifacts/sbom.cdx.json
#>
param(
    [Parameter(Mandatory)] [string]$PublishDir,
    [Parameter(Mandatory)] [string]$Version,
    [Parameter(Mandatory)] [string]$Output
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$PublishDir = (Resolve-Path $PublishDir).Path

# Versión y nombre CPE de cada DLL, comprobados contra el propio archivo (native/identidad.json). Una biblioteca desconocida detiene la compilación.
. (Join-Path $root 'native/Identidad.ps1')
$listProblems = @(Test-IdentityList)
if ($listProblems) { throw "native/identidad.json:`n  $($listProblems -join "`n  ")" }

# De quién es cada biblioteca y con qué licencia: la misma lista de la que salen los avisos (tools/ci/Test-Licenses.ps1).
$owners = Get-Content (Join-Path $root 'licencias/componentes.json') -Raw -Encoding UTF8 | ConvertFrom-Json

function Get-Sha256([string]$path) { (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant() }

$components = [Collections.Generic.List[object]]::new()

# Cada DLL y, a continuación, lo que lleva compilado dentro y no se ve como archivo (OpenSSL en qpdf, PCRE2 en el traductor…).
# thor:analisis dice si Grype la puede revisar (automatico) o si hay que hacerlo a mano, y por qué: tools/ci/Write-Coverage.ps1 lo cuenta.
function Add-Native([IO.FileInfo]$file, [string]$group) {
    $relative = $file.FullName.Substring($PublishDir.Length).TrimStart('\', '/') -replace '\\', '/'
    foreach ($item in Get-NativeIdentity $relative $file.FullName) {
        $slug = ($item.Nombre.ToLowerInvariant() -replace '[^a-z0-9+]+', '-').Trim('-')
        $c = [ordered]@{ type = 'library'; 'bom-ref' = "native:$relative"; group = $group; name = $item.Nombre }
        if ($item.Dentro) {
            $c.'bom-ref' = "dentro:$relative/$slug"
            $c.group = 'incluido en otra biblioteca'
            $owner = $owners | Where-Object { $_.nombre -eq $item.Componente }
            $where = @{ name = 'thor:incluido-en'; value = $relative }
        }
        else {
            $c.hashes = @(@{ alg = 'SHA-256'; content = $item.Sha256 })
            $owner = $owners | Where-Object { @($_.archivos | Where-Object { $_ -and $relative -match $_ }).Count } | Select-Object -First 1
            $where = @{ name = 'thor:path'; value = $relative }
        }
        if ($owner) { $c.licenses = @(@{ expression = $owner.licencia }) }
        if ($item.Version) {
            $c.version = $item.Version
            $c.purl = "pkg:generic/$([uri]::EscapeDataString($slug))@$($item.Version)"
        }
        if ($item.Cpe) { $c.cpe = "cpe:2.3:a:$($item.Cpe):$($item.Version):*:*:*:*:*:*:*" }
        $c.properties = @($where, @{ name = 'thor:analisis'; value = $(if ($item.Cpe) { 'automatico' } else { 'manual' }) })
        if ($item.Manual) { $c.properties += @{ name = 'thor:motivo'; value = $item.Manual } }
        if ($item.Nota) { $c.properties += @{ name = 'thor:version-segun'; value = $item.Nota } }
        $components.Add($c)
    }
}

$tessLock = Get-Content (Join-Path $root 'native/tesseract/tesseract.lock.json') -Raw | ConvertFrom-Json
$bergLock = Get-Content (Join-Path $root 'native/bergamot/bergamot.lock.json') -Raw | ConvertFrom-Json

# DLL nativas: PDFium en la carpeta principal; qpdf y sus bibliotecas MinGW en la carpeta «qpdf». Las de .NET
# (firmadas por Microsoft) se describen abajo por paquete.
foreach ($f in Get-ChildItem $PublishDir -Filter 'pdfium*.dll' -File) { Add-Native $f 'pdfium' }
foreach ($f in Get-ChildItem (Join-Path $PublishDir 'qpdf') -Filter *.dll -File) { Add-Native $f $(if ($f.Name -like '*qpdf*') { 'qpdf' } else { 'qpdf (dependencias)' }) }
foreach ($f in Get-ChildItem (Join-Path $PublishDir 'ocr') -Filter *.dll -File) {
    # Sustitutos propios de libcurl y libarchive (native/tesseract/stubs): no son esas bibliotecas, así que se declaran como parte de THOR.
    if ($f.Length -lt 16KB -and $f.Name -match '^(libcurl-4|libarchive-13)\.dll$') {
        $components.Add([ordered]@{
            type = 'library'; 'bom-ref' = "native:ocr/$($f.Name)"; group = 'thor-pdf (sustituto)'; name = [IO.Path]::GetFileNameWithoutExtension($f.Name); version = $Version
            hashes = @(@{ alg = 'SHA-256'; content = (Get-Sha256 $f.FullName) }); licenses = @(@{ expression = 'Apache-2.0' })
            properties = @(@{ name = 'thor:path'; value = "ocr/$($f.Name)" }, @{ name = 'thor:analisis'; value = 'propio' })
        })
        continue
    }
    Add-Native $f 'tesseract'
}
foreach ($f in Get-ChildItem (Join-Path $PublishDir 'traductor') -Filter *.dll -File) { Add-Native $f 'bergamot' }

# Datos y modelos (no ejecutables, pero se distribuyen y verifican).
foreach ($p in $tessLock.tessdata.PSObject.Properties) {
    $components.Add([ordered]@{
        type = 'data'; 'bom-ref' = "data:tessdata/$($p.Name)"; group = 'tesseract'; name = $p.Name; version = $tessLock.tessdataCommit
        hashes = @(@{ alg = 'SHA-256'; content = $p.Value }); licenses = @(@{ license = @{ id = 'Apache-2.0' } })
    })
}
foreach ($pair in $bergLock.models.PSObject.Properties) {
    foreach ($kind in 'model', 'lex', 'vocab') {
        $m = $pair.Value.$kind
        $components.Add([ordered]@{
            type = 'machine-learning-model'; 'bom-ref' = "model:$($pair.Name)/$kind"; group = 'bergamot'
            name = "translations-$($pair.Name)-$kind"; version = $pair.Value.version
            hashes = @(@{ alg = 'SHA-256'; content = $m.sha256 }); licenses = @(@{ license = @{ id = 'MPL-2.0' } })
        })
    }
}

# Paquetes de ejecución de .NET incluidos en la versión autocontenida (los que Grype cruza con los avisos de GitHub).
foreach ($deps in Get-ChildItem $PublishDir -Filter '*.deps.json' -File) {
    $json = Get-Content $deps.FullName -Raw | ConvertFrom-Json
    foreach ($lib in $json.libraries.PSObject.Properties) {
        if ($lib.Value.type -notin 'runtimepack', 'package') { continue }
        $id, $ver = $lib.Name -split '/', 2
        $id = $id -replace '^runtimepack\.', ''
        $ref = "nuget:$id@$ver"
        if ($components | Where-Object { $_.'bom-ref' -eq $ref }) { continue }
        $components.Add([ordered]@{ type = 'framework'; 'bom-ref' = $ref; group = 'dotnet'; name = $id; version = $ver; purl = "pkg:nuget/$id@$ver" })
    }
}

$bom = [ordered]@{
    bomFormat    = 'CycloneDX'
    specVersion  = '1.5'
    serialNumber = "urn:uuid:$([guid]::NewGuid())"
    version      = 1
    metadata     = [ordered]@{
        timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        tools     = @(@{ vendor = 'THOR PDF'; name = 'tools/New-Sbom.ps1' })
        component = [ordered]@{
            type = 'application'; 'bom-ref' = 'thor-pdf'; name = 'THOR PDF'; version = $Version
            licenses = @(@{ license = @{ id = 'Apache-2.0' } }); purl = "pkg:generic/thor-pdf@$Version"
        }
    }
    components   = $components
}
$bom | ConvertTo-Json -Depth 8 | Set-Content $Output -Encoding utf8
$natives = @($components | Where-Object { $_.'bom-ref' -match '^(native|dentro):' -and $_.group -ne 'thor-pdf (sustituto)' })
$automatic = @($natives | Where-Object { $_.cpe }).Count
Write-Host "SBOM: $($components.Count) componentes. Nativas: $($natives.Count), $automatic con análisis automático y $($natives.Count - $automatic) con revisión manual → $Output"
