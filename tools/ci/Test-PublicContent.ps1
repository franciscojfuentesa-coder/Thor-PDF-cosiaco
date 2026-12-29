#Requires -Version 7
<#
.SYNOPSIS
  Comprueba que en este repositorio público no haya credenciales, certificados, datos personales ni documentos internos.

.DESCRIPTION
  Mira todos los archivos versionados y el autor de cada commit. Conviene ejecutarlo antes de subir: lo que llega a un repositorio público se da por visto, aunque se borre después.
  Los mensajes dicen dónde está el problema, pero no copian lo encontrado: el registro de GitHub también es público.
#>
param([string]$Root = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))
$ErrorActionPreference = 'Stop'

# Archivos que nunca van. Los internos se nombran para que una copia desde el repositorio privado no los traiga por descuido.
$names = '(^|/)(CLAUDE(\.local)?\.md|\.claude|\.env[^/]*|id_(rsa|ed25519)[^/]*)(/|$)', '\.(pfx|p12|pem|key|snk|jks|keystore|cer|crt|p7x|msix|msixupload|appx|zip|log|dmp)$',
    '^docs/(estado-actual|hoja-de-ruta|criterios|entorno-desarrollo|publicacion|distribucion-privada|sitio-publico|analisis-|politica-de-firma|riesgos)[^/]*$', '^docs/(pruebas|store|android)/'
$texts = [ordered]@{
    'una clave privada'                    = '-----BEGIN [A-Z ]*PRIVATE KEY'
    'una credencial'                       = '\b(gh[pousr]_[A-Za-z0-9]{30,}|github_pat_\w{40,}|AKIA[0-9A-Z]{16}|AIza[\w-]{35}|xox[abprs]-[\w-]{10,}|sk-[A-Za-z0-9_-]{32,}|npm_[A-Za-z0-9]{36})'
    'una contraseña o clave escrita'       = '(?i)\b(client_?secret|api_?key|access_?token)\b\s*[:=]\s*[''"][^''"\s]{12,}[''"]'
    'el identificador de editor de la Store' = '(?i)CN=[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-'
    'un enlace a una sesión de trabajo'    = 'claude\.ai/(code|share|chat)|session_[A-Za-z0-9]{20,}'
    'una carpeta personal'                 = '(?i)[A-Z]:\\+Users\\+(?!(Public|usuario|ejemplo|user|demo|ana|<|\{|%))[A-Za-z0-9._-]{2,}|/(home|Users)/(?!(runner|user|usuario|ejemplo)\b)\w+/'
}
$mail = [regex]'(?i)[\w.+-]+@(gmail|googlemail|hotmail|outlook|live|yahoo|icloud|proton(mail)?)\.[a-z.]{2,6}\b'
$problems = [Collections.Generic.List[string]]::new()

$files = @(& git -C $Root -c core.quotepath=off ls-files)
if ($LASTEXITCODE -ne 0 -or -not $files) { throw 'No se pudo leer la lista de archivos de git.' }
foreach ($path in $files) {
    foreach ($n in $names) { if ($path -match $n) { $problems.Add("${path}: este archivo no va en un repositorio público"); break } }
    $full = Join-Path $Root $path
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
    if ($path -eq 'tools/ci/Test-PublicContent.ps1') { continue } # contiene los patrones
    # Latin1 no pierde bytes: sirve también para mirar dentro de los PDF y las imágenes.
    $text = [IO.File]::ReadAllText($full, [Text.Encoding]::Latin1)
    foreach ($t in $texts.GetEnumerator()) {
        $m = [regex]::Match($text, $t.Value)
        if ($m.Success) { $problems.Add("${path}:$($text.Substring(0, $m.Index).Split("`n").Count): parece $($t.Key)") }
    }
    # Los textos de licencias de terceros llevan el correo de sus autores, y deben quedar tal cual.
    if ($path -notlike 'licencias/*') {
        $m = $mail.Match($text)
        if ($m.Success) { $problems.Add("${path}:$($text.Substring(0, $m.Index).Split("`n").Count): parece un correo personal") }
    }
    # Una imagen generada o retocada puede traer su procedencia, su autor o el lugar donde se tomó.
    if ($path -match '\.(png|jpe?g|ico)$' -and $text -cmatch 'c2pa|caBX|tEXt|iTXt|zTXt|eXIf|Exif\x00|http://ns\.adobe\.com/xap') { $problems.Add("${path}: la imagen lleva metadatos") }
}
foreach ($line in @(& git -C $Root log --all --format='%H %ae %ce') | Select-Object -Unique) {
    $sha, $people = $line -split ' '
    if ($people | Where-Object { $_ -notmatch '@users\.noreply\.github\.com$|^noreply@github\.com$' }) { $problems.Add("commit $($sha.Substring(0, 9)): su autor no usa el correo reservado de GitHub") }
}
if ($problems.Count) { throw "Hay contenido que no debe ser público:`n  $($problems -join "`n  ")" }
Write-Host "  $($files.Count) archivos revisados: sin credenciales, certificados, datos personales ni documentos internos."
