#!/usr/bin/env bash
# Campaña con PDF y mensajes dañados al azar, en Linux. Uso: tools/desarrollo/motor-en-linux/campana.sh [minutos, 15] [procesos, 4] [primera semilla]
# Antes: probar.sh, que compila. Lo que cierre o bloquee al motor queda en $THOR_LINUX/hallazgos, con su PDF. Un hallazgo sin corregir no se sube a este repositorio, que es público.
set -uo pipefail
minutes=${1:-15}; count=${2:-4}; first=${3:-$RANDOM}; work=${THOR_LINUX:-/tmp/thor-linux}; out="$work/hallazgos"; mkdir -p "$out"
one() {
  local seed=$1 end=$((SECONDS + minutes * 60))
  while [ $SECONDS -lt $end ]; do
    THOR_CAMPANA=$((end - SECONDS)) THOR_SEMILLA=$seed THOR_HALLAZGOS="$out" dotnet test "$work/pruebas/bin/Debug/net10.0/ThorPdf.Engine.Tests.dll" --filter HostileCampaign > "$out/salida-$seed.log" 2>&1
    grep -q 'Test host process crashed' "$out/salida-$seed.log" || return 0
    # El proceso cayó: se guarda el PDF que estaba usando y se sigue con otra semilla.
    cp "$out/probando-$seed.pdf" "$out/CAIDA-$seed.pdf"; cp "$out/probando-$seed.txt" "$out/CAIDA-$seed.txt"
    seed=$((seed + 1000))
  done
}
for i in $(seq "$count"); do one $((first + i)) & done
wait
cat "$out"/resumen-*.txt; ls "$out"/CAIDA-* 2>/dev/null || echo 'Ninguna caída.'
