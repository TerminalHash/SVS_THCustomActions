#!/usr/bin/env bash
# Generate ADV scenario JSONs from the separated CSVs.
#   ./svs_csv2scenario.sh --csv Working_Files/THCustomActions_JSON/csv \
#                --out Working_Files/THCustomActions_JSON/out
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec python3 "$SCRIPT_DIR/svs_csv2scenario.py" "$@"
