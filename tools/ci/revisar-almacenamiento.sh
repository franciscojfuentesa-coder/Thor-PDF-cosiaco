#!/usr/bin/env bash
# Suma lo que ocupan los artefactos guardados en GitHub y termina con error si pasan del límite, para que GitHub avise. Solo lee; no borra nada.
# Uso: GH_TOKEN=… tools/ci/revisar-almacenamiento.sh dueño/repositorio [MB]
set -euo pipefail
repo=$1; limit=${2:-300}
list=$(mktemp); trap 'rm -f "$list"' EXIT
page=1
while :; do
  body=$(gh api "repos/$repo/actions/artifacts?per_page=100&page=$page")
  [ "$(jq '.artifacts | length' <<<"$body")" -gt 0 ] || break
  jq -r '.artifacts[] | select(.expired | not) | [.size_in_bytes, .name, .created_at[0:10], .expires_at[0:10]] | @tsv' <<<"$body" >> "$list"
  page=$((page + 1))
done
read -r count total < <(awk -F'\t' '{ s += $1 } END { printf "%d %.1f\n", NR, s / 1e6 }' "$list")
echo "### Almacenamiento de Actions: $total MB en $count artefactos (aviso sobre $limit MB; la cuota es 500 MB)"
echo
if [ "$count" -gt 0 ]; then
  echo '| Artefacto | MB | Creado | Vence |'
  echo '|---|---|---|---|'
  sort -t$'\t' -k1,1nr "$list" | awk -F'\t' 'NR <= 10 { printf "| %s | %.1f | %s | %s |\n", $2, $1 / 1e6, $3, $4 }'
fi
if awk -v t="$total" -v l="$limit" 'BEGIN { exit !(t > l) }'; then
  echo "::error title=Almacenamiento de Actions::Hay $total MB en artefactos y el aviso está en $limit MB. Sobre 500 MB, GitHub bloquea las compilaciones." >&2
  exit 1
fi
