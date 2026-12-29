<#
.SYNOPSIS
  Qué versión es cada biblioteca nativa y con qué nombre se busca en la base de vulnerabilidades. Lo usan tools/New-Sbom.ps1 y tools/ci/Test-Identity.ps1.

.DESCRIPTION
  Muchas DLL no declaran su versión, y sin ella Grype no las revisa: se quedaban fuera sin que nadie lo notara. native/identidad.json la anota junto al SHA-256 del archivo del que se
  averiguó. Si la DLL cambia, lo anotado deja de valer y la compilación se detiene, en vez de seguir declarando una versión que ya no es.
    archivo o dentro  la DLL, o la DLL que la lleva compilada dentro
    version, bloqueo  la versión, o el archivo de bloqueo que la fija
    texto             cómo leerla del propio archivo; debe dar una sola y la misma
    cpe               fabricante:producto, tal como está en la base NVD (comprobado con una copia del 2026-12-27)
    manual            por qué no se puede revisar sola. Toda biblioteca lleva «cpe» o «manual»: ninguna queda sin decir
    nota              cómo se supo la versión, si no se puede leer
#>
$identityRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$identity = Get-Content (Join-Path $identityRoot 'identidad.json') -Raw -Encoding UTF8 | ConvertFrom-Json

function Get-LockedIdentity([string]$name) {
    $lock = Get-Content (Join-Path $identityRoot "$name/$name.lock.json") -Raw -Encoding UTF8 | ConvertFrom-Json
    switch ($name) {
        'pdfium' { @{ version = $lock.pdfiumVersion; sha256 = $lock.dllSha256 } }
        'qpdf' { @{ version = $lock.tag.TrimStart('v'); sha256 = $null } }
        'bergamot' { @{ version = "0.0.0-$($lock.translationsCommit.Substring(0, 12))"; sha256 = $null } } # se compila aquí: su huella cambia cada vez
    }
}

# Lo que se puede revisar sin las DLL. Devuelve los problemas.
function Test-IdentityList {
    $pdfiumTag = (Get-Content (Join-Path $identityRoot 'pdfium/pdfium.lock.json') -Raw -Encoding UTF8 | ConvertFrom-Json).tag
    if ($identity.pdfium -ne $pdfiumTag) { "lo que PDFium lleva dentro se anotó para $($identity.pdfium) y se usa $pdfiumTag" }
    $seen = @{}
    foreach ($e in @($identity.archivos) + @($identity.incluidas)) {
        $name = if ($e.archivo) { $e.archivo } else { "$($e.nombre) en $($e.dentro)" }
        if ($seen[$name]) { "${name}: está dos veces" }
        $seen[$name] = $true
        if ([bool]$e.cpe -eq [bool]$e.manual) { "${name}: debe llevar «cpe» o «manual», uno solo" }
        if ($e.cpe -and $e.cpe -notmatch '^[a-z0-9_+.-]+:[a-z0-9_+.-]+$') { "${name}: el nombre «$($e.cpe)» no es fabricante:producto" }
        if ($e.cpe -and -not $e.version -and -not $e.bloqueo) { "${name}: sin versión no se puede revisar" }
        if ($e.archivo -and -not $e.bloqueo -and $e.sha256 -notmatch '^[0-9a-f]{64}$') { "${name}: falta su SHA-256" }
        if ($e.dentro -and -not @($identity.archivos | Where-Object { $_.archivo -eq $e.dentro }).Count) { "${name}: $($e.dentro) no está en la lista" }
    }
}

# Una DLL y lo que lleva dentro, con su versión ya comprobada contra el archivo. Se detiene si no la conoce o si algo no calza.
function Get-NativeIdentity([string]$relative, [string]$file) {
    $entry = $identity.archivos | Where-Object { $_.archivo -eq $relative }
    if (-not $entry) { throw "${relative}: biblioteca sin identificar. Averigüe su versión y anótela en native/identidad.json." }
    $locked = if ($entry.bloqueo) { Get-LockedIdentity $entry.bloqueo } else { @{ version = $entry.version; sha256 = $null } }
    $expected = if ($entry.sha256) { $entry.sha256 } else { $locked.sha256 }
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected -and $hash -ne $expected) { throw "${relative}: el archivo cambió (SHA-256 $hash) y la versión anotada, $($locked.version), ya no vale. Compruébela y actualice native/identidad.json." }
    $text = $null
    foreach ($e in @($entry) + @($identity.incluidas | Where-Object { $_.dentro -eq $relative })) {
        $name = if ($e.archivo) { $relative } else { "$($e.nombre) en $relative" }
        $version = if ($e.archivo) { $locked.version } else { $e.version }
        if ($e.texto) {
            if (-not $text) { $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($file)) }
            $found = @([regex]::Matches($text, $e.texto) | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
            if ($found.Count -ne 1 -or $found[0] -ne $version) { throw "${name}: el archivo dice «$($found -join ', ')» y está anotada la $version. Corrija native/identidad.json." }
        }
        [pscustomobject]@{
            Nombre = if ($e.archivo) { [IO.Path]::GetFileNameWithoutExtension($relative) } else { $e.nombre }
            Dentro = $e.dentro; Componente = $e.componente; Version = $version; Cpe = $e.cpe; Manual = $e.manual; Nota = $e.nota; Sha256 = $hash
        }
    }
}
