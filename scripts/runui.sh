#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
exec python -B scripts/offline.py ui "$@"
