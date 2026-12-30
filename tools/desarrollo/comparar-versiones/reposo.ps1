<#
.SYNOPSIS
  Cuánto trabaja THOR cuando nadie lo usa: con un documento quieto a la vista, y minimizado.
.DESCRIPTION
  Abre el programa publicado como cualquiera, sin nada agregado, espera a que termine de dibujar y suma el procesador, la memoria y lo escrito en disco de la ventana y sus motores durante -Seconds.
  De a una versión: dos a la vez se repartirían la máquina.
#>
param([System.Collections.IDictionary]$Variants, [string]$Pdf, [string]$Out, [int]$Rounds = 2, [int]$Seconds = 180)
$ErrorActionPreference = 'Stop'
Add-Type 'using System; using System.Runtime.InteropServices; public static class Ventana { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int how); }'
if (-not (Test-Path $Out)) { 'documento;ronda;variante;valores' | Set-Content $Out -Encoding UTF8 }

# La ventana y los motores que abrió ella, y ningún otro.
function Read-Use([int]$Id) {
    $all = @(Get-CimInstance Win32_Process -Filter "ProcessId = $Id or ParentProcessId = $Id")
    if (-not ($all | Where-Object ProcessId -eq $Id)) { throw 'THOR se cerró solo.' }
    [pscustomobject]@{
        Cpu = ($all | ForEach-Object { [double]$_.KernelModeTime + [double]$_.UserModeTime } | Measure-Object -Sum).Sum / 10000
        Private = ($all | ForEach-Object { [double]$_.PageFileUsage * 1KB } | Measure-Object -Sum).Sum / 1MB
        Written = ($all | ForEach-Object { [double]$_.WriteTransferCount } | Measure-Object -Sum).Sum / 1KB
        Engines = $all.Count - 1
    }
}

$names = @($Variants.Keys)
$culture = [Globalization.CultureInfo]::InvariantCulture
foreach ($round in 1..$Rounds) {
    for ($i = 0; $i -lt $names.Count; $i++) {
        $name = $names[($i + $round) % $names.Count]
        $process = Start-Process (Join-Path $Variants[$name] 'ThorPdf.exe') -ArgumentList "`"$Pdf`"" -PassThru
        try {
            Start-Sleep 45
            foreach ($state in 'quieto', 'minimizado') {
                if ($state -eq 'minimizado') {
                    $process.Refresh()
                    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Sin ventana.' }
                    [void][Ventana]::ShowWindow($process.MainWindowHandle, 6)
                    Start-Sleep 30
                }
                $before = Read-Use $process.Id
                Start-Sleep $Seconds
                $after = Read-Use $process.Id
                $minutes = $Seconds / 60
                # Si un motor descansó entre medio, su procesador ya no se puede leer: lo gastado hasta ahí no cuenta, y se ve en «motores».
                $values = 'cpu_ms_por_minuto={0:0.0};privada_mb={1:0.0};escrito_kb_por_minuto={2:0.0};motores={3}' -f ([Math]::Max(0, $after.Cpu - $before.Cpu) / $minutes), $after.Private,
                    ([Math]::Max(0, $after.Written - $before.Written) / $minutes), $after.Engines
                if ($culture.NumberFormat.NumberDecimalSeparator -ne (Get-Culture).NumberFormat.NumberDecimalSeparator) { $values = $values.Replace(',', '.') }
                "reposo-$state;$round;$name;$values" | Add-Content $Out -Encoding UTF8
                Write-Host "[MEDICION] $name, ${state}: $values"
            }
        }
        finally {
            if (-not $process.HasExited) { [void]$process.CloseMainWindow(); if (-not $process.WaitForExit(15000)) { $process.Kill() } }
        }
    }
}
