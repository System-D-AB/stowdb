#!/usr/bin/env bash
# Origin: Highway, scripts/install-service.sh (spec 002 design § 7).
# Install StowDB as a systemd service and start it (spec 002 R5.2).
# Usage:  sudo bash scripts/install-service.sh [unit-name]   (default: stowdb)
#   One line runs at a time: if the unit already runs another line (server/<major>/), it is stopped and re-pointed
#   at this one; the other line's data and configuration are left untouched, so running its install script again
#   goes back. Run several servers on one host by giving each its own unit name and a configuration with its own
#   api.port, explorer.port and dataDir.
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "This must run as root (sudo bash scripts/install-service.sh)." >&2
    exit 1
fi

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UNIT_NAME="${1:-stowdb}"
UNIT_PATH="/etc/systemd/system/${UNIT_NAME}.service"
TEMPLATE="$ROOT/scripts/stowdb.service"

if [ ! -f "$TEMPLATE" ]; then
    echo "Unit template not found at '$TEMPLATE'." >&2
    exit 1
fi

# An archive made on Windows carries no execute bit.
chmod +x "$ROOT/bin/stowdbs"
LINE="$(cat "$ROOT/LINE" 2>/dev/null || echo "(unversioned)")"

# Re-point the one unit. A unit that runs another line is stopped and disabled first, and named.
if [ -f "$UNIT_PATH" ]; then
    OLD_ROOT="$(sed -n 's#^WorkingDirectory=##p' "$UNIT_PATH" | head -1)"
    if [ "$OLD_ROOT" = "$ROOT" ]; then
        echo "'${UNIT_NAME}' already runs this line ($ROOT); reinstalling it."
    else
        echo "'${UNIT_NAME}' runs another line: ${OLD_ROOT:-unknown}"
        echo "Replacing it with line $LINE ($ROOT). To go back later, run that line's scripts/install-service.sh."
    fi
    systemctl stop "$UNIT_NAME" || true
    systemctl disable "$UNIT_NAME" >/dev/null 2>&1 || true
fi

# A port still held now belongs to a server started by hand, or to another program. Refuse, naming it.
# The ports are read from the lines --validate prints: "  api.port : 5000", "  explorer.port : 5001".
EFFECTIVE="$("$ROOT/bin/stowdbs" --validate --config "$ROOT/config/stowdb.json")" || {
    echo "The configuration is not valid; the service was not installed." >&2
    exit 1
}
PORTS="$(printf '%s\n' "$EFFECTIVE" | sed -n 's/^ \+api\.port \+: \+\([0-9]\+\).*/\1/p')"
if printf '%s\n' "$EFFECTIVE" | grep -q '^ \+explorer\.enabled \+: \+True'; then
    PORTS="$PORTS $(printf '%s\n' "$EFFECTIVE" | sed -n 's/^ \+explorer\.port \+: \+\([0-9]\+\).*/\1/p')"
fi
for PORT in $PORTS; do
    HOLDER="$(ss -ltnpH "sport = :$PORT" 2>/dev/null | head -1)"
    if [ -n "$HOLDER" ]; then
        echo "Port $PORT is already in use: $HOLDER" >&2
        echo "Stop it, then run this script again." >&2
        exit 1
    fi
done

# Bake the install root into the unit (the template ships with __ROOT__ placeholders).
sed "s#__ROOT__#${ROOT}#g" "$TEMPLATE" > "$UNIT_PATH"

systemctl daemon-reload
systemctl enable "$UNIT_NAME"
systemctl start "$UNIT_NAME"

echo "Installed and started '${UNIT_NAME}': StowDB line $LINE from $ROOT."
echo "  status: systemctl status ${UNIT_NAME}"
echo "  logs  : journalctl -u ${UNIT_NAME} -f      (and $ROOT/logs/)"
echo "  token : sudo cat $ROOT/config/admin.token  (written once, on the first start)"
systemctl --no-pager status "$UNIT_NAME" || true
