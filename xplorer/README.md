# Xplorer Link

A modern Windows replacement for FCD's X-Link 95, for the Xplorer / Xploder
PlayStation cheat cartridge. It talks to the cartridge through the LPTUSB
adapter (firmware `LPTUSB7`, see `../firmware`). It needs no patched exe, no
DLL shim and no registry settings.

Status: early. It can read the cartridge but cannot yet write to it.

| Feature | Command | State |
|---|---|---|
| Connect, cartridge info (1F023000h) | 5702h, 5747h | done |
| Menu or game state | 5757h | done |
| Freeze / unfreeze the game | 574Ch / 5752h | done |
| Read memory | 5747h GetMem | done |
| Fast read (trainer) | 5754h TurboGetMem | done |
| Back up the cheat ROM (1F000000h, 512 KB) | 5747h | done |
| Download the cheat list (X-Link `@Parse FCD` text file) | 5747h | done |
| Trainer (search for changing values) | 5754h | planned |
| Cheat list editor (kept in %APPDATA%\XplorerLink\cheats.txt) | – | done |
| Upload a cheat list (whole 512 KB ROM to 80080000h, burned by the cartridge; backup + read-back check) | 5755h | done, test with care |
| Write memory | 5753h | planned |

## Projects

- `src/XplorerLink.Core`: the protocol.
  - `LptUsbLink` is the serial link to the adapter (`x`/`y`/`t`/`W` commands).
  - `XplorerClient` holds the Xplorer commands.
- `src/XplorerLink.App`: the WinForms app (`XplorerLink.exe`).
- `src/XplorerLink.Cli`: the command-line tool (`xplorer.exe`), used for testing:

```
xplorer [--port COM6] info
xplorer [--port COM6] state
xplorer [--port COM6] read  <addr> <len> [file]
xplorer [--port COM6] turbo <addr> <len> [file]
xplorer [--port COM6] backup <file>
xplorer [--port COM6] cheats <file.txt>
xplorer parse <rom.bin> <file.txt>
xplorer check <in.txt> <out.txt>
xplorer image <rom.bin> <list.txt> <out.bin>   # the image an upload would burn
```

Addresses and lengths are decimal, or hex with a `0x` prefix or `h` suffix.

## Build

Requires the .NET 10 SDK.

```
dotnet build -c Release
```

## Notes

- Close X-Link 95 first. Only one program can open the adapter's COM port.
- After an error or a cancel, the app disconnects. Connect again to put the
  cartridge handshake back in step.
- The protocol is described in `../PROTOCOL.md` ("Xplorer protocol") and on
  the psx-spx "Cheat Devices" page.
