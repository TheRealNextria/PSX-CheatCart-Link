#!/bin/sh
# Compiles the firmware to firmware/LPTUSB.hex (Linux or WSL)
# Requires: arduino-cli with core arduino:avr  (default ~/.local/bin/arduino-cli)
set -e
cd "$(dirname "$0")"
ACLI="${ACLI:-$HOME/.local/bin/arduino-cli}"
"$ACLI" compile --fqbn arduino:avr:leonardo --warnings all --output-dir /tmp/lptfw LPTUSB
cp /tmp/lptfw/LPTUSB.ino.hex LPTUSB.hex
echo "Done: firmware/LPTUSB.hex"
