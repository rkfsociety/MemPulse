#!/usr/bin/env bash
# Install a portable Linux release for the current user or into a protected system directory.
set -euo pipefail

SOURCE_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
ICON="$SOURCE_DIR/MemPulse.png"
if [[ ! -f "$ICON" ]]; then ICON="$SOURCE_DIR/Assets/MemPulse.png"; fi
if [[ ! -f "$SOURCE_DIR/MemPulse" || ! -f "$SOURCE_DIR/MemPulse.Helper" || ! -f "$ICON" ]]; then
  echo "Run this script from the extracted MemPulse Linux release." >&2
  exit 1
fi

if [[ "${1:-}" == "--system" ]]; then
  if [[ "$EUID" -ne 0 ]]; then
    echo "System installation requires root." >&2
    exit 1
  fi
  APP_DIR="/opt/MemPulse"
  DESKTOP_DIR="/usr/local/share/applications"
  for path in "$APP_DIR" "$APP_DIR/MemPulse" "$APP_DIR/MemPulse.Helper" "$APP_DIR/MemPulse.png" "$DESKTOP_DIR/mempulse.desktop"; do
    if [[ -L "$path" ]]; then echo "Refusing symbolic link: $path" >&2; exit 1; fi
  done
  if [[ -e "$APP_DIR" ]]; then
    owner="$(stat -c %u "$APP_DIR")"
    mode="$(stat -c %a "$APP_DIR")"
    if [[ "$owner" != 0 ]] || (( (8#$mode & 8#022) != 0 )); then
      echo "Refusing an unprotected installation directory: $APP_DIR" >&2
      exit 1
    fi
  fi
  install -d -o root -g root -m 755 "$APP_DIR" "$DESKTOP_DIR"
elif [[ -z "${1:-}" ]]; then
  DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
  APP_DIR="$DATA_HOME/MemPulse"
  DESKTOP_DIR="$DATA_HOME/applications"
else
  echo "Usage: bash install-linux.sh [--system]" >&2
  exit 1
fi
mkdir -p "$APP_DIR" "$DESKTOP_DIR"
if [[ "${1:-}" != "--system" ]]; then rm -f "$APP_DIR/MemPulse.Linux"; fi
install -m 755 "$SOURCE_DIR/MemPulse" "$APP_DIR/MemPulse"
install -m 755 "$SOURCE_DIR/MemPulse.Helper" "$APP_DIR/MemPulse.Helper"
install -m 644 "$ICON" "$APP_DIR/MemPulse.png"

cat > "$DESKTOP_DIR/mempulse.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=MemPulse
Comment=Linux memory and process monitor
Exec="$APP_DIR/MemPulse"
Icon=$APP_DIR/MemPulse.png
Terminal=false
Categories=System;Monitor;
DESKTOP
chmod 644 "$DESKTOP_DIR/mempulse.desktop"
echo "MemPulse installed: $APP_DIR"
echo "Desktop entry: $DESKTOP_DIR/mempulse.desktop"
