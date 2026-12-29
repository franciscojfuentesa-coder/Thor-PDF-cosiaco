<#
.SYNOPSIS
  Decide qué paquetes se guardan en GitHub al terminar la compilación.

.DESCRIPTION
  Siempre se generan y se comprueban; guardarlos es lo que ocupa la cuota de 500 MB, y una sola compilación completa ya pesaba 553 MB. Por eso solo se guardan cuando alguien los pide o
  cuando se va a publicar una versión nueva. Reglas y motivos: docs/integracion-continua.md.
#>
param(
    [Parameter(Mandatory)] [string]$Evento,
    [string]$Referencia = '',
    [string]$Autor = '',
    [string]$Mensaje = '',      # del último commit de la rama
    [string]$Pedido = '',       # al iniciar la compilación a mano
    [switch]$EtiquetaExiste     # la versión ya está publicada
)
$ErrorActionPreference = 'Stop'

$dependabot = $Autor -eq 'dependabot[bot]' -or $Referencia -like 'refs/heads/dependabot/*'
$release = $Evento -eq 'push' -and ($Referencia -like 'refs/tags/v*' -or ($Referencia -eq 'refs/heads/main' -and -not $EtiquetaExiste))

$words = @()
# El texto de una propuesta de Dependabot trae notas de otros proyectos: no se le hace caso.
if ($dependabot) { }
elseif ($Evento -eq 'workflow_dispatch') { $words = @($Pedido) }
elseif ($Evento -eq 'pull_request') {
    $words = @([regex]::Matches($Mensaje, '(?i)\[paquetes?\s+([^\]]+)\]') | ForEach-Object { $_.Groups[1].Value })
}
$words = @($words | ForEach-Object { $_ -split '[\s,]+' } | Where-Object { $_ -and $_ -notin 'y', 'ninguno' } | ForEach-Object { $_.ToLowerInvariant() })
$unknown = @($words | Where-Object { $_ -notin 'store', 'portable', 'prueba', 'todos' })
# Se dice al comienzo: enterarse al final de que faltó el paquete costaría otra compilación.
if ($unknown) { throw "Paquete desconocido: $($unknown -join ', '). Use store, portable, prueba o todos." }

$all = 'todos' -in $words
[ordered]@{
    store       = $release -or $all -or 'store' -in $words
    portable    = $release -or $all -or 'portable' -in $words
    prueba      = $all -or 'prueba' -in $words
    publicar    = $release
    # Una compilación a mano que solo pide el portable tampoco arma los MSIX: se arman y se comprueban cuando se pide el de la Store.
    sininstalar = $dependabot -or ($Evento -eq 'workflow_dispatch' -and $words.Count -gt 0 -and -not ($words | Where-Object { $_ -ne 'portable' }))
}
