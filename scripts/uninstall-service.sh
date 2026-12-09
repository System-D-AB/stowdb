#!/usr/bin/env bash
# Origin: Highway, scripts/uninstall-service.sh (spec 002 design § 7).
# Stop and remove the StowDB systemd service (spec 002 R5.3).
# Usage:  sudo bash scripts/uninstall-service.sh [unit-name]   (default: stowdb)
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "This must run as root (sudo bash scripts/uninstall-service.sh)." >&2
    exit 1
fi

UNIT_NAME="${1:-stowdb}"
UNIT_PATH="/etc/systemd/system/${UNIT_NAME}.service"

systemctl stop "$UNIT_NAME" 2>/dev/null || true
systemctl disable "$UNIT_NAME" 2>/dev/null || true
rm -f "$UNIT_PATH"
systemctl daemon-reload

echo "Removed '${UNIT_NAME}'. (Data, configuration and logs under the install directory are left as they are.)"
