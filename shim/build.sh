#!/bin/sh
# Builds LPTUSB.dll on Linux/WSL. Requires: gcc-mingw-w64-i686
cd "$(dirname "$0")" && i686-w64-mingw32-gcc -O2 -s -Wall -shared -o ../gspro/LPTUSB.dll lptusb.c lptusb.def -static-libgcc && echo "Done: gspro/LPTUSB.dll"
