#!/usr/bin/env bash
# Origin: Highway, scripts/run.sh (spec 002 design § 7).
# Run the StowDB server in the foreground (for testing and manual runs).
# Usage:  bash scripts/run.sh [extra stowdbs arguments]
# This line's config/stowdb.json is passed automatically unless you give your own --config.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="$ROOT/bin/stowdbs"

if [ ! -x "$BIN" ]; then
    chmod +x "$BIN" 2>/dev/null || true
fi
if [ ! -f "$BIN" ]; then
    echo "Could not find the stowdbs binary at '$BIN'." >&2
    exit 1
fi

CFG="$ROOT/config/stowdb.json"
ARGS=()
case " $* " in
    *" --config "*) ;;                                   # the caller gave one
    *) [ -f "$CFG" ] && ARGS+=(--config "$CFG") ;;
esac

exec "$BIN" "${ARGS[@]}" "$@"
