# Xplorer Link

A modern Windows replacement for FCD's X-Link 95, for the Xplorer / Xploder
PlayStation cheat cartridge. It talks to the cartridge through the LPTUSB
adapter (firmware `LPTUSB7` or later: `../../firmware` for the Pro Micro,
`../../firmware-rp2350` = `LPTUSB8` for the RP2350-Plus). It needs no patched
exe, no DLL shim and no registry settings.

Status: works with the LPTUSB7 adapter; tested on hardware with Xplorer firmware 2.008 and 2.19 PRO.

Supported cartridge firmware (checked against 45 ROM dumps, Xplorer / Xploder / X-Terminator):

| Release | Cheat list | Download | Upload |
|---|---|---|---|
| 1.09x, 1.97 (V1) | 1F023000h (1.091: 1F01F000h) | yes | yes |
| 2.00x (V2) | 1F025000h | yes | yes |
| 2.1x, 2.2x (PRO) | 1F02B000h | yes | yes |
| 3.x, 4.x (FX, LIT, petitPRO, DX) | compressed (LZW) | yes | yes; 4.50 PRO (England): uploads loaded slowly ("0% used") because a 512 KB burn wiped the "VMSF" marker at the top of the chip; now 384 KB, tested on hardware |

The app finds the information block ("(C) 1997… FCD … release …") and follows its pointer to the
list, so no addresses per release are needed. Names may use the firmware's word codes 01h..07h
("Infinite", "Unlimited", " Lives", "Player", " Energy", " Time", "Money"); they are shown as
words, and an upload uses them again when the cartridge's own list did. An unchanged list uploads
byte for byte the same.

Compressed lists (3.x / 4.x): header with the compressed and the decoded size (32 bit LE each), then
14-bit LZW codes, MSB first; the dictionary holds codes 256..3FFEh and is not reset, 3FFFh ends the
stream, then the last byte is filled with 0 bits and one 00 byte follows. The decoded data is the
list plus 4 FF bytes, and in many of FCD's lists one byte more (00h, once FFh) that the header's decoded
size does not count. The 4.50 PRO (England) firmware writes that byte itself when a cheat is added on
the console, so Xplorer Link always writes it too (the cartridge's own value, else 00h). (It was first
thought to cause the slow loading of a 4.50 PRO; that turned out to be the "VMSF" marker, see Upload.) Lists that already have
it are rebuilt byte for byte the same as FCD's; for the others only the header and the stream end change. Lists written by PS1 Cheat Rom Editor have no end code and keep FCD's old header sizes (seen on a 4.50 PRO: header 37821 bytes, stream 37841): the stream is read up to the end code or up to erased flash, a stale decoded size is accepted when erased flash follows, and an upload writes correct sizes and the end code again.

**4.50 PRO firmware bug (England, 25-10-1999):** when a cheat is saved on the console, the firmware
rewrites the compressed list from the second 256-byte flash page on, but never the first page (header
and first bytes of the stream, 40400h-404FFh). A change that reaches those first bytes breaks the list:
a new game (the firmware puts it at the top) or a cheat in one of the first games leaves the old first
page in front of the new stream, and the menu then shows only the first few games. Found with chip dumps
(read with a programmer); it happens with FCD's original list too, without Xplorer Link. Cheats added
further down the list are saved correctly, and lists uploaded with Xplorer Link are written whole. 4.52
PRO (05-11-1999) rewrites the first page with a new header; there, cheats added on the console and with
Xplorer Link keep working (tested). The stale header sizes seen in some lists (and copied by PS1 Cheat
Rom Editor) are probably left by this firmware: it never rewrites the header.

| Feature | Command | State |
|---|---|---|
| Connect, cartridge info (1F023000h); Info also shows the PS1 BIOS (BCD date at BFC00100h, "System ROM Version x.y mm/dd/yy R" text near BFC7FF32h) | 5702h, 5747h | done; BIOS tested on hardware (3.0 E) |
| Dump BIOS: reads BFC00000h-BFC7FFFFh (512 KB; each read block checked with the cartridge's 16-bit checksum), shows the CRC-32 and whether the FreePSXBoot folder knows it, then saves it as `ps1_bios_<version><region>_<crc32>.bin` (own use only) | 5747h | done; not yet tested on hardware |
| Menu or game state | 5757h | done |
| Freeze / unfreeze the game | 574Ch / 5752h | done |
| Read memory (Mem Edit; addresses checked against the PS1 memory map, optional auto refresh with changed bytes marked) | 5747h GetMem | done |
| Fast read (trainer) | 5754h TurboGetMem | done |
| Back up the cheat ROM (1F000000h, 512 KB) | 5747h | done |
| Download the cheat list (X-Link `@Parse FCD` text file) | 5747h | done |
| Trainer (search for changing values; the state is saved in %APPDATA%\XplorerLink\search.bin and can be resumed) | 5754h | done |
| Cheat list editor (kept in %APPDATA%\XplorerLink\cheats.txt) | – | done |
| Upload a cheat list (burned by the cartridge; backup + read-back check). FX cartridges (3.x / 4.x PRO, AT29C040A, 512 KB chip of which the PS1 sees 384 KB): 384 KB to 80080000h, so the hidden top 128 KB stays as it is. It holds "VMSF" + 4 zero bytes at 7FFF8h; without them a 4.50 PRO loads its list slowly and shows "0% used" (found with a programmer: the same 4.50 image works with the marker and not without). A 512 KB burn, as X-Link 95 does, overwrites that marker. 384 KB burn tested on a 4.50 PRO: "OF", ROM checked, list loads fast with the right percentage; a 256 KB chip (1.x / 2.00x) gets 256 KB to 80040000h as the DOS X-Link, else it answers "FF" and shows a purple screen (with 256 KB: "OF", green screen, tested on 2.008) | 5755h | done, test with care |
| Restore ROM: burn a saved 512 KB ROM backup (for example `rom_before_upload_*.bin`) or a chip dump (256 KB, filled up as a mirror; 384 KB, filled up with FFh) byte for byte, with the same steps as an upload (backup of the current ROM, burn, reset, read-back check); refuses a file without an Xplorer information block or for another flash size, warns when the release differs | 5755h | done; not yet tested on hardware |
| Write memory (Mem Edit, double-click a byte, Set Value in the search list) | 5753h SetMem | done |
| Watch list (named addresses per game, live values; kept in %APPDATA%\XplorerLink\watch.txt) | 5754h | done |
| Lock Value: the PC writes a value again 5 times a second (a trainer without uploading) | 5753h | done |
| Test now in Edit Cheats: write a cheat once (encryption keys 4-7 decrypted, 8/16/32-bit writes, 7x/9x conditions); decoded view of the codes | 5753h, 5754h | done |
| Grab on firmware 4.x: the whole video memory (1024 x 512) in 32 x 32 tiles, as X-Link 95 does it (5714h set to 0 around it, game frozen); view as 15 or 24 bit (FMV), select a part, save as PNG or BMP; the last grab is kept in %APPDATA%\XplorerLink\grabs | 5713h, 5714h | done; these are "new" commands (psx-spx: in v4.52, not in v2.005). Tested: 2.008 does not answer 5714h (X-Link 95 also gets an all-white grab there); 2.19 PRO answers 5714h but sends no data for 5713h. On 1.x-3.x the app uses 5750h instead; not yet tried on a 4.x cartridge |
| Grab on firmware 1.x-3.x (the DOS X-Link 1.091 screen grab; the Grab button picks it by release): in the Xplorer menu the cartridge encodes the screen as a PCX file and sends it as packets FFh EEh 'W' Len32 Data[Len], ended by FFh EEh 'C' x. Freeze the game on the wanted frame, press RESET, then grab from the menu (the picture stays in the video memory); kept as %APPDATA%\XplorerLink\grabs\last_grab.pcx | 5750h | done; works on 2.19 PRO: the whole video memory (1024 x 512, 24-bit PCX, 1537 packets, about 1.5 minutes). Also answers on 2.008 (about 3 minutes), but its menu draws over the frozen game picture at the top left, so the grab shows the menu; two grabs were identical, so the transfer is reliable. The window shows only the screen area (top left, 320 x 240 by default, or the lower buffer) unless "Whole video memory" is chosen |
| Mem Card (Memory Card Manager, from the DOS X-Link 1.09; Xplorer menu only): both cards side by side, read as soon as the window opens; format a card (as the PS1 BIOS: "MC" header, 15 free directory frames, empty broken-frame list, copy of the header in frame 63; the DOS X-Link only marks the 15 entries as deleted); copy a save from one card to the other, import a .PSX save to a card (free blocks only; data first, directory frames last, everything read back and compared), list the saves, export a save as a DOS X-Link .PSX file (36h-byte header: file name at 0, title at 15h, then the save; byte for byte the same as the DOS X-Link makes), save the whole card (128 KB) as a .mcd image, or write a whole .mcd image to a card (the card is read first and kept as backup_slotN_*.mcd; only the frames that differ are written, the "MC" header last; then read back and compared). FreePSXBoot... (per card): reads the whole PS1 BIOS once (512 KB) and takes its CRC-32; a dialog then picks the image from the FreePSXBoot folder and its subfolders (names `...-YYYYMMDD-bios-VER-DATE-REGION-CRC32-slotN.mcd`): the BIOS (this PS1's, or another one for a card meant for another console) and the slot the card will boot from (by default the slot it is written in; the image for the other slot can be written to move the card there later). The newest build is written. A FreePSXBoot card is recognised by its directory entry "FreePSXBoot" and shown as such; its directory and frame 16 are compared with the images in the folder to show the BIOS and the slot it boots from (the builds share these frames, so the build is not known). The list shows each save's icon (16-colour palette at 60h of the first frame, 16 x 16 4-bit picture in the next frame). Kept in %APPDATA%\XplorerLink\saves. Commands: 5707h (Rx 1 byte, before the first card command), 570Bh Slot8 (Rx 0 = card present), 570Dh Port8 Sector16 (Rx 80h bytes, no checksum; port 00h = slot 1, 10h = slot 2), 570Eh Port8 Sector16 Data[80h] (write, no reply). A new save takes the first free blocks (directory byte A0h-A3h): 51h / 52h / 53h for first / middle / last block, size and name in the first, next block at 8, XOR of bytes 0-7Eh at 7Fh, as the DOS X-Link writes them | 5707h, 570Bh, 570Dh, 570Eh | done; list with icons, export, copy and format tested on hardware; import, image write and FreePSXBoot not yet |
| Freeze Frame (from the DOS X-Link): step the game a set number of ms and freeze it again | 574Ch / 5752h | done |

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
- The protocol is described in `../../PROTOCOL.md` ("Xplorer protocol") and on
  the psx-spx "Cheat Devices" page.
