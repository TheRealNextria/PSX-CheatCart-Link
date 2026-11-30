#!/bin/sh
# Builds LPTUSB.dll (GSPro) and XLUSB.dll (X-Link 95) on Linux/WSL.
# Requires: gcc-mingw-w64-i686
set -e
cd "$(dirname "$0")"
CC="i686-w64-mingw32-gcc -O2 -s -Wall -shared -static-libgcc"
$CC -o ../gspro/LPTUSB.dll lptusb.c lptusb.def && echo "Done: gspro/LPTUSB.dll"
mkdir -p ../xlink95
$CC -o ../xlink95/XLUSB.dll lptusb.c xlusb.def && echo "Done: xlink95/XLUSB.dll"
