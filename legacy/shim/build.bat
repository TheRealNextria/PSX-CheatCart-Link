@echo off
rem Builds LPTUSB.dll (32-bit). Requires MinGW-w64 i686 (e.g. w64devkit-x86) in PATH.
i686-w64-mingw32-gcc -O2 -s -shared -o LPTUSB.dll lptusb.c lptusb.def -static-libgcc -Wl,--enable-stdcall-fixup
if errorlevel 1 (
  rem in w64devkit-x86 the compiler is simply called gcc
  gcc -m32 -O2 -s -shared -o LPTUSB.dll lptusb.c lptusb.def -static-libgcc -Wl,--enable-stdcall-fixup
)
if exist LPTUSB.dll echo Done: LPTUSB.dll
