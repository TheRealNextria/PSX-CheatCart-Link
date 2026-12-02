# Xplorer Link

A modern Windows replacement for FCD's X-Link 95, for the Xplorer / Xploder
PlayStation cheat cartridge. It talks to the cartridge through the LPTUSB
adapter (firmware `LPTUSB7`, see `../firmware`). It needs no patched exe, no
DLL shim and no registry settings.

Status: works with the LPTUSB7 adapter; tested on hardware with Xplorer firmware 2.008 and 2.19 PRO.

Supported cartridge firmware (checked against 45 ROM dumps, Xplorer / Xploder / X-Terminator):

| Release | Cheat list | Download | Upload |
|---|---|---|---|
| 1.09x, 1.97 (V1) | 1F023000h (1.091: 1F01F000h) | yes | yes |
| 2.00x (V2) | 1F025000h | yes | yes |
| 2.1x, 2.2x (PRO) | 1F02B000h | yes | yes |
| 3.x, 4.x (FX, LIT, petitPRO, DX) | compressed (LZW) | yes | yes, not yet tested on hardware |

The app finds the information block ("(C) 1997… FCD … release …") and follows its pointer to the
list, so no addresses per release are needed. Names may use the firmware's word codes 01h..07h
("Infinite", "Unlimited", " Lives", "Player", " Energy", " Time", "Money"); they are shown as
words, and an upload uses them again when the cartridge's own list did. An unchanged list uploads
byte for byte the same.

Compressed lists (3.x / 4.x): header with the compressed and the decoded size (32 bit LE each), then
14-bit LZW codes, MSB first; the dictionary holds codes 256..3FFEh and is not reset, 3FFFh ends the
stream, then the last byte is filled with 0 bits and one 00 byte follows. The decoded data is the
list plus 4 FF bytes. Xplorer Link compresses exactly like this; for 20 of the 21 FX / LIT ROM dumps
the result is byte for byte the same as FCD's own (the 21st differs only in that final padding byte).

| Feature | Command | State |
|---|---|---|
| Connect, cartridge info (1F023000h) | 5702h, 5747h | done |
| Menu or game state | 5757h | done |
| Freeze / unfreeze the game | 574Ch / 5752h | done |
| Read memory (Mem Edit; addresses checked against the PS1 memory map, optional auto refresh with changed bytes marked) | 5747h GetMem | done |
| Fast read (trainer) | 5754h TurboGetMem | done |
| Back up the cheat ROM (1F000000h, 512 KB) | 5747h | done |
| Download the cheat list (X-Link `@Parse FCD` text file) | 5747h | done |
| Trainer (search for changing values; the state is saved in %APPDATA%\XplorerLink\search.bin and can be resumed) | 5754h | done |
| Cheat list editor (kept in %APPDATA%\XplorerLink\cheats.txt) | – | done |
| Upload a cheat list (whole 512 KB ROM to 80080000h, burned by the cartridge; backup + read-back check) | 5755h | done, test with care |
| Write memory (Mem Edit, double-click a byte, Set Value in the search list) | 5753h SetMem | done |
| Watch list (named addresses per game, live values; kept in %APPDATA%\XplorerLink\watch.txt) | 5754h | done |
| Lock Value: the PC writes a value again 5 times a second (a trainer without uploading) | 5753h | done |
| Test now in Edit Cheats: write a cheat once (encryption keys 4-7 decrypted, 8/16/32-bit writes, 7x/9x conditions); decoded view of the codes | 5753h, 5754h | done |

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
- Cancel stops between two commands (reads go in parts of 16 KB), so the
  cartridge and the game always continue and the app stays connected.
- After an error the app disconnects. Connect again to put the cartridge
  handshake back in step.
- Running it needs the .NET 10 Desktop Runtime; building it needs the .NET 10
  SDK.
- The protocol is described in `../PROTOCOL.md` ("Xplorer protocol") and on
  the psx-spx "Cheat Devices" page.
