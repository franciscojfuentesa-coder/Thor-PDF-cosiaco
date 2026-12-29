#Requires -Version 5.1
<#
.SYNOPSIS
  Comprueba que ningún flujo pueda escribir, publicar ni alcanzar otro repositorio.

.DESCRIPTION
  Aquí se desarrolla y se prueba. Nada se publica, y ningún flujo tiene credenciales: con el permiso automático de GitHub, solo de lectura, basta. Tampoco se admiten los
  eventos que dan más permisos a una propuesta ajena, ni una acción que no esté fijada por su commit.
#>
param([string]$Workflows = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) '.github/workflows'))
$ErrorActionPreference = 'Stop'
$problems = [Collections.Generic.List[string]]::new()
foreach ($file in Get-ChildItem $Workflows -File | Where-Object { $_.Extension -in '.yml', '.yaml' }) {
    $n = 0; $limited = $false
    foreach ($line in Get-Content $file.FullName -Encoding UTF8) {
        $n++
        $code = $line -replace '(^|\s)#.*$', ''
        $where = "$($file.Name):$n"
        if ($code -match '^permissions:\s*$') { $limited = $true }
        if ($code -match '\bsecrets\b') { $problems.Add("${where}: usa una credencial guardada; solo se admite github.token") }
        if ($code -match '^\s*(-\s*)?(repository|ssh-key|token)\s*:') { $problems.Add("${where}: apunta a otro repositorio o cambia la credencial") }
        if ($code -match '\bgit\s+push\b|\bgit\s+remote\s+set-url\b') { $problems.Add("${where}: sube cambios por git") }
        if ($code -match '\bgh\s+release\s+(create|upload|edit|delete)\b') { $problems.Add("${where}: publica versiones") }
        if ($code -match 'write-all|^\s*[a-z-]+\s*:\s*write\b') { $problems.Add("${where}: pide permiso de escritura") }
        if ($code -match '\b(pull_request_target|workflow_run|issue_comment)\b') { $problems.Add("${where}: usa un evento que da más permisos a una propuesta ajena") }
        if ($code -match '(--repo[ =]|repos/|github\.com/)\S*franciscojfuentesa-coder/') { $problems.Add("${where}: nombra otro repositorio del proyecto") }
        if ($code -match '\bself-hosted\b|^\s*runs-on:(?!\s*(windows|ubuntu)-latest\s*$)') { $problems.Add("${where}: usa un ejecutor que no es de los estándar gratuitos") }
        if ($code -match '^\s*(-\s*)?uses:\s*(?!\./)' -and $code -notmatch '@[0-9a-f]{40}\s*$') { $problems.Add("${where}: la acción no está fijada por su commit") }
    }
    if (-not $limited) { $problems.Add("$($file.Name): no limita sus permisos") }
}
if ($problems.Count) { throw "Los flujos no son seguros:`n  $($problems -join "`n  ")" }
Write-Host '  Ningún flujo puede escribir, publicar ni alcanzar otro repositorio.'
