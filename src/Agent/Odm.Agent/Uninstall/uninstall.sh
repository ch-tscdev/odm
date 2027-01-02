#!/bin/sh
# Open Device Manager - removes the agent from this machine. Written by the agent at service start.
#
#   sudo /opt/odm-agent/uninstall.sh [--keep-data]
#
#   --keep-data   keep the registration, settings and logs in /var/lib/odm-agent (and /etc/odm-agent)
set -eu

INSTALL_DIR=/opt/odm-agent
STATE_DIR=/var/lib/odm-agent
CONFIG_DIR=/etc/odm-agent
UNIT=/etc/systemd/system/odm-agent.service
KEEP=0

while [ $# -gt 0 ]; do
  case "$1" in
    --keep-data) KEEP=1; shift ;;
    -h|--help) echo "Usage: sudo $INSTALL_DIR/uninstall.sh [--keep-data]"; exit 0 ;;
    *) echo "Error: Unknown option: $1" >&2; exit 2 ;;
  esac
done

[ "$(id -u)" -eq 0 ] || { echo "Error: Please run as root (sudo)." >&2; exit 1; }

# Started by the agent itself (e.g. a script package): stopping the service would end this script half-way.
if grep -q '/odm-agent\.service' /proc/self/cgroup 2>/dev/null; then
  if [ "$KEEP" -eq 1 ]; then set -- --keep-data; fi
  exec systemd-run --unit=odm-agent-uninstall --collect --no-block /bin/sh "$INSTALL_DIR/uninstall.sh" "$@"
fi

cd /

# A running self-update would start the service again and put the program back.
systemctl stop odm-agent-update.service >/dev/null 2>&1 || true

if [ -f "$UNIT" ]; then
  systemctl disable --now odm-agent >/dev/null 2>&1 || true
  if systemctl is-active --quiet odm-agent; then
    echo "Error: The service odm-agent could not be stopped." >&2
    exit 1
  fi
  rm -f "$UNIT"
  systemctl daemon-reload
fi
systemctl reset-failed odm-agent >/dev/null 2>&1 || true

if [ "$KEEP" -eq 0 ]; then
  rm -rf "$STATE_DIR" "$CONFIG_DIR"
fi
rm -rf "$INSTALL_DIR"

echo "The agent has been removed."

# Pinned versions stay locked, otherwise the next system update would change them unasked.
if command -v apt-mark >/dev/null 2>&1; then
  HELD=$(apt-mark showhold 2>/dev/null | tr '\n' ' ') || HELD=''
  if [ -n "$HELD" ]; then echo "Packages still held at their version (release with 'apt-mark unhold <package>'): $HELD"; fi
fi
