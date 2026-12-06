#!/bin/sh
# Compiles the RP2350 firmware to firmware-rp2350/LPTUSB_RP2350.uf2 (Linux or WSL)
# Requires: arduino-cli with core rp2040:rp2040 (earlephilhower Arduino-Pico):
#   arduino-cli core install rp2040:rp2040 --additional-urls \
#     https://github.com/earlephilhower/arduino-pico/releases/download/global/package_rp2040_index.json
# From Windows:  wsl.exe -d <distro> -- sh /mnt/d/.../firmware-rp2350/build.sh
export PATH="$HOME/.local/bin:/usr/local/bin:/usr/bin:/bin"
set -e
cd "$(dirname "$0")"
ACLI="${ACLI:-$HOME/.local/bin/arduino-cli}"
FQBN="rp2040:rp2040:waveshare_rp2350_plus"
"$ACLI" compile --fqbn "$FQBN" --warnings all --output-dir /tmp/lptfw-rp2350 LPTUSB_RP2350
cp /tmp/lptfw-rp2350/LPTUSB_RP2350.ino.uf2 LPTUSB_RP2350.uf2
echo "Done: firmware-rp2350/LPTUSB_RP2350.uf2"
