# Shark Link

A modern Windows replacement for Datel's GSPro ("PSX Utilities"), for the
PlayStation GameShark / Action Replay (Datel V3 boards). It talks to the
cartridge through the LPTUSB adapter (firmware `LPTUSB7` or later: `../../firmware`
for the Pro Micro, `../../firmware-rp2350` = `LPTUSB8` for the RP2350-Plus).
It needs no patched exe, no DLL shim and no registry settings. Layout and
workflow follow Xplorer Link (`../xplorer-link`).

Status: all 18 GameShark ROM dumps and a real cartridge download parse and
rebuild byte for byte offline. Tested on hardware with a GameShark Pro 3.2:
connecting, downloading the code list (the same list as GSPro gets) and
uploading it (an edited list, still there after a console reset), and in
a game memory read / write, the memory dump, Set value and the trainer search
(a command starts within a few ms), the memory cards (list, read, write,
delete, format, .mcd images; a game loads a save written this way) and the
BIOS dump. Test now is not yet tested on hardware.

A **GameShark 2.0 - 2.4** works too, through its 8-bit Comms Link (RP2350-Plus
adapter, `LPTUSB8` or later): code list download and upload, memory, search and
memory cards. Tested on hardware with a GameShark 2.2 and a Datel Equalizer; see
[GameShark 2.0 - 2.4](#gameshark-20---24).

## Which cartridges

Code list download and upload over the cable work with the **Pro 3.1 and 3.2
releases** only: GameShark Pro 3.1 / 3.2 and the Datel sister cartridges with
the same 3.2 menu. This was found by unpacking the menu program of each ROM in
`PSX cart roms\X_ROMS_extracted` (`ar3.enc` in the ROM's file table,
LZARI-packed) and reading its command table:

| Release | Type / version sent by 66h | Main menu commands | Code list over the cable |
|---|---|---|---|
| GameShark Pro 3.2 | 1 / 131h | 64h-67h, 6Fh, 72h-75h, 77h-7Dh | yes |
| Action Replay Pro (UK) 3.2 | 2 / 131h | the same | yes (not tested on hardware) |
| Pro Action Replay 3 (Japan) 3.2 | 3 / 131h | the same | yes (not tested on hardware) |
| Game Buster (Germany) 3.2 | 4 / 131h | the same | yes (not tested on hardware) |
| Action Replay Pro (France) 3.2 | 5 / 131h | the same | yes (not tested on hardware) |
| GameShark Pro 3.1 | 1 / 12Fh | the same, the same 7Ch / 7Dh code | yes (GSPro refuses it: it asks for 131h) |
| GameShark Pro 3.0 | 1 / 12Ch | 65h, 66h, 67h, 72h | no |
| Action Replay Pro (France) 3.0 | 5 / 12Dh | 64h-67h, 72h-75h, 77h-7Bh (no 7Ch / 7Dh) | no |
| GameShark 2.41, 2.42; Action Replay 2.8, 2.81; Pro Action Replay 2 2.5, 2.6; Game Buster 2.81; Equalizer 3.0, 3.1 | – | the menu does not answer the cable | no |
| GameShark 2.0 - 2.4 | – | the Comms Link (`i` -> `d`, `n` -> `o`, then a command) | yes, through the boot update link (see below) |
| GameShark 1.99 and the Action Replay / Game Buster / Equalizer releases with `psx..2.bin` | – | the Comms Link | no (not tried) |

The Japanese list uses half-width katakana in its names (bytes A1h..DFh). Shark
Link shows them as katakana and writes them to text files as the same single
bytes, as Shift-JIS does.

Shark Link refuses Download and Upload on other cartridges. The ROM dumps of
all releases can still be opened in Edit Cheats and saved as a ROM image with a
new list, for a flash programmer.

| Feature | Command | State |
|---|---|---|
| Connect, get in step (nibble 3, then `G`/`g`, `T`/`t`) | – | done |
| Menu or game | 65h | done |
| Cartridge type and version (main menu) | 66h | done |
| Download the code list (main menu) | 7Dh | done |
| Upload the code list: backup of the old list, send, flash write, read back and compare | 7Ch, 7Dh | done |
| Code list editor (kept in %APPDATA%\SharkLink\cheats.txt, GSPro text format) | – | done |
| Open GameShark ROM dumps (1.99 to Pro 3.2), save a ROM image with an edited list | – | done |
| Read / write memory in a game (Memory window) | 01h / 02h | done |
| Trainer search (Begin, Greater, Less, ...), state kept in %APPDATA%\SharkLink\search.bin | 01h | done |
| Test now in Edit Cheats (80/30 writes, Dx/Ex conditions, 50 repeaters) | 01h / 02h | done |
| Mem Card window: both cards, titles and icons, copy, export / import (.PSX), delete, format (main menu) | 73h, 74h, 78h-7Bh | done |
| Whole-card .mcd images, built from and written as saves (not a raw copy) | 73h, 74h, 78h, 7Ah | done |
| Dump BIOS (512 KB, version and CRC-32) and the BIOS version in Cart Info (in a game) | 01h | done |
| Flash a new ROM (Pro 3.0 - 3.2, main menu), see [Flash ROM](#flash-rom) | 67h | done |

## Memory cards

The GameShark reaches the cards through the BIOS file functions on `bu00:` /
`bu10:` (menu program 800AB6A8h-800ABB48h, Pro 3.2): 74h lists the saves (name
and size), 73h reads a save, 78h writes one (an existing save with the same
name is deleted first), 79h deletes, 7Ah formats, 7Bh says whether a name
exists (`?` and `*` work). It has no command for raw card frames, so:

- A **.mcd image** is built from the saves (fresh directory, saves in blocks
  1-15). The saves are the same; the layout of the real card may differ.
  Writing an image formats the card and writes its saves one by one; the old
  saves are kept as an image in `%APPDATA%\SharkLink\saves` first.
- **FreePSXBoot** cannot be put on a card this way (it needs a broken
  directory entry). Take FreePSXBoot cards out before using the cards: the
  first card command after power-on runs the BIOS `_bu_init`, which hangs the
  PS1 on such a card.
- 74h answers FFh for a card that has been in its slot since the PS1 was
  switched on: the menu marks a card ready only when its status changes.
  **Pull the card out and put it back once** while the GameShark menu runs;
  after that the card can be listed every time. The other card commands do
  not need this, but they need one 74h first (it sets up the card BIOS).
- Every write is read back and compared. A save is read at about 2 KB/s, a
  block written and checked in about 9 s.

## GameShark 2.0 - 2.4

Choose **2.0 – 2.4** next to Connect. These cartridges have no V3 cable port
but an 8-bit link (D0-D7, STB, ACK), which only the RP2350-Plus adapter can
drive (firmware command `C`). The protocol is in `GameShark2Client` and
`GameShark2Boot`.

- **Connect** finds the cartridge in its main menu or in a game (ping 7: 1 =
  menu, 2 = game). In a game the Memory window, the trainer search, Get State
  and the BIOS dump work: the cheat engine reads (1, with an 8-bit sum per
  block) and writes (9) memory, the ROM at 1F000000h included.
- **Download / Upload Codes** go through the boot update link: the menu has no
  command that sends the list. Shark Link asks to switch the PS1 off and on (or
  reset it) with the switch on; at power-on the cartridge answers `W` with `R`,
  then `B` -> `W` opens its update link. Shark Link loads a small program into
  RAM (`X`), which reads the 256 KB ROM and writes flash pages. The whole ROM
  is kept in `%APPDATA%\SharkLink\backups` (`gs2_rom_*.bin`) first. An upload
  writes only the changed 128-byte pages of the list area (2C000h-3B000h on
  2.0-2.2, 24000h-39000h on 2.3 / 2.4), reads them back and compares. `U`
  (erase both chips) is never used. Disconnect restarts the PS1 to the menu.
- **When a game runs**, no reset is needed: Shark Link writes the same program
  into RAM through the cheat engine (9), sets the saved return address to it
  (14, register 28 = ra, uncached A0100000h) and leaves (13). The game stops;
  the program's `Q` restarts the PS1.
- **Dump BIOS** reads the BIOS at 1FC00000h (see the Equalizer below). A memory
  read block with a wrong sum is read again (3 tries).
- **Mem Card**: while the window is open the GameShark shows its memory card
  screen ("PC in control", main menu 5, 1). It lists title and size per save;
  the file name comes only with the save's data, so Read Card reads every save
  (about 3 s per block). Export, import, copy and .mcd images (save) work; a
  write deletes a save with the same name first and is read back and compared.
  The screen has no usable delete or format, so Delete, Format and Write Image
  are off. An empty slot and no card look the same. Card commands wait up to
  30 s for the screen while it loads the cards.

### Datel Equalizer

Choose **Equalizer** next to Connect. It has the same Comms Link, menu commands,
cheat engine and memory card screen (tested: Connect, memory, search, BIOS dump,
memory cards, code list download), with two differences found in its ROM
(`equalizer.bin`, "Version 1.0", list at 2C000h):

- Its boot code has **no update link** (no `W` / `R` / `B`). The code list is
  only reachable from a running game: Download / Upload Codes ask to start one
  first. The menu loads only C000h bytes of list (1F04C000h-1F057FFFh), so an
  upload that would end after 38000h is refused. Upload is not tested yet.
- Its in-game read (1) treats addresses as signed: everything below 1F800000h,
  BFC00000h included, is read from RAM at `(addr & FFFFFFh) | 80000000h`, which
  hangs the PS1 for the BIOS. Shark Link sends KSEG0/KSEG1 addresses of the
  BIOS, scratchpad and I/O as their KUSEG mirror (1FC00000h, ...), which the
  Equalizer does not remap.

## Flash ROM

**Flash ROM...** (Control) writes a whole new ROM to a GameShark Pro 3.0 - 3.2
or one of its Datel sister cartridges (version 12Ch or later, V3 cable, main
menu). It uses the cartridge's own upgrade command 67h, the one GSPro uses for
`psxgs_p.enc`. Tested on hardware: a GameShark Pro 3.2 flashed with the
GameShark Pro 3.2 and with the Action Replay Pro (UK) 3.2 ROM.

- The file can be a plain ROM dump (`.bin`, 128 - 512 KB) or an encrypted
  `.enc` such as `psxgs_p.enc`. Shark Link encrypts a plain dump itself and
  checks the `So` marker at 10h that the cartridge checks too.
- A ROM of another brand (an Action Replay ROM on a GameShark, ...) and an
  image with data after 384 KB (512 KB cartridges only) each get their own
  warning; No is the default.
- **Keep codes** (Yes): the cartridge keeps its own code list and settings and
  takes everything else from the image. No: the list in the image replaces
  them.
- On a Pro 3.1 / 3.2 the code list is downloaded into
  `%APPDATA%\SharkLink\backups` first (`codes_before_flash_*`). The ROM itself
  cannot be backed up over the cable (see [Backups](#backups)).
- The cartridge receives the image (about a minute), checks the sum, decrypts
  it, writes and verifies each flash chip and resets. Shark Link waits for the
  new main menu and shows the new version; with Keep codes it compares the list
  with the backup.

A flash that goes wrong leaves a cartridge that does not start. Have a recovery
route ready before flashing, such as Unirom or a flash programmer. The CLI has
the same functions: `sharklink flash <rom.bin|rom.enc> yes [replace-codes]`,
and offline `sharklink romcrypt encrypt|decrypt <in> <out>`.

## Backups

The GameShark does not give out its own ROM: in a game, reads of
1F000000h..1F03FFFFh are answered with RAM from 80010000h, and the main menu
has no memory read at all. A full ROM backup over the cable is therefore not
possible. Instead, every upload first downloads the list that is on the
cartridge and keeps it, exactly as it came, in `%APPDATA%\SharkLink\backups`
(`codes_before_upload_*.bin`, plus a `.txt` copy). That is everything an upload
replaces. **Backups...** in the main window opens such a file as the working
list, so Upload Codes puts it back.

Before anything is sent, the list is encoded, decoded again and compared. After
the upload the list is downloaded again and compared byte for byte.

## ROM formats

Checked against the 18 dumps in `PSX cart roms\X_ROMS_extracted\gameshark`
(`sharklink roundtrip <folder>`): every list is found and rebuilt byte for
byte, and so is the whole ROM image.

| Release | Chip | List | Format |
|---|---|---|---|
| 1.99 | 128 KB | 1C000h | V1 |
| 2.0, 2.1, 2.2 | 256 KB | 2C000h (area up to 3B000h) | V2 |
| 2.3, 2.4 | 256 KB | 24000h | V2 |
| 2.41, 2.42, Pro 3.0, 3.1, 3.2 | 256 / 384 KB | 1F000h (area up to 34000h = 86016 bytes) | V2 |
| Pro 3.2 | 512 KB | 5F000h | V2 |

V2 (also what the cartridge sends and receives over the cable):

```
list  := gameCount (4 bytes, big endian), game * gameCount, [00h]
game  := name 00h, cheatCount (1 byte), cheat * cheatCount
cheat := name 00h, flags (bit 7 = on by default, bits 0-6 = code count), code * count
code  := address (4 bytes, big endian), value (2 bytes, big endian)
```

V1 (GameShark 1.99):

```
game  := name 00h, '0'+cheatCount, '0'+masterCount, [pad], master code * masterCount, cheat * cheatCount
cheat := name 00h, '0'+codeCount, '1' (on) or '0', [pad], code * codeCount
code  := address (4 bytes, little endian), value (2 bytes, little endian), 00h 00h
```

The padding (00h) only comes before codes, up to a multiple of 4 from the list
start. The list ends where a game name starts with FFh (erased flash). No list
is compressed.

Names use word tokens:

| Byte | V2 (GSPro's table) | V1 (1.99) |
|---|---|---|
| FFh | `Infinite ` | `INFINITE ` |
| FEh | `Always ` | `HEALTH` |
| FDh | `Player ` | `TEAM` |
| FCh | `Unlimited ` | `HAVE ` |
| FBh | `Activate ` | `UNLIMITED ` |
| FAh | `Health` | `MAXIMUM ` |
| F9h | `Energy` | `MISSILES` |
| F8h | `Lives` | |
| F7h | `Have ` | |
| F6h | `Key` | |

The button symbols of the cartridge font are shown as symbols: 9Ch as △
(triangle) and 9Eh as □ (square); X is written as the letter. Text files hold
them as those single bytes; `{9C}` and `{9E}` are read too (in
files and when typed in Edit Cheats). Other bytes outside printable ASCII are
shown as `{9D}`. A new or renamed name is encoded with the longest token at
each position. 51 of about 25,000 names in the dumps are stored without tokens
(mostly in 2.0); they keep their original bytes while unchanged.

Some dumps (2.0 "special", the 2.1 `.rom` files) hold old list data after the
counted games. It is kept as it is.

## Projects

- `src/SharkLink.Core`: the protocol and the formats.
  - `LptUsbLink` is the serial link to the adapter (`X`/`B`/`W`/`R` commands).
  - `Cartridge` is what the windows use; `GameSharkClient` holds the Pro 3.x
    commands, `GameShark2Client` the 2.x Comms Link (menu, game, memory cards)
    and `GameShark2Boot` the 2.x boot update link (code list, ROM).
  - `CheatList`, `NameCodec` and `GameSharkRom` handle the code list.
- `src/SharkLink.App`: the WinForms app (`SharkLink.exe`).
- `src/SharkLink.Cli`: the command-line tool (`sharklink.exe`), used for testing:

```
sharklink roundtrip <rom or folder>...            offline test: parse and rebuild byte for byte
sharklink parse <rom.bin | codes.bin> <list.txt>
sharklink check <in.txt> <out.txt>
sharklink image <rom.bin> <list.txt> <out.bin>     ROM image with a new list (flash programmer)
sharklink [--port COM6] info
sharklink [--port COM6] download <codes.bin> [list.txt]
sharklink [--port COM6] upload <list.txt | codes.bin>   (reads back and compares)
sharklink [--port COM6] read <addr> <len> [file]         in a game
sharklink [--port COM6] write <addr> <hex bytes>         in a game
sharklink [--port COM6] cards                            main menu: the saves on both cards
sharklink [--port COM6] cardread <slot> <name> <bytes> <file> | cardwrite <slot> <name> <file>
sharklink [--port COM6] cardexists <slot> <name> | carddelete <slot> <name> | cardformat <slot> yes
sharklink [--port COM6] cardscan <slot>                  names via 7Bh wildcards (slow, about 1 min per save)
sharklink mcdlist <image.mcd> [rebuilt.mcd]              offline: the saves in a card image
sharklink [--port COM9] v2dump <rom.bin>                 2.x, at power-on: read the ROM, show the list
sharklink [--port COM9] v2flash <list.txt | rom.bin>     2.x, at power-on: write the changed list pages
```

## Build

Requires the .NET 10 SDK.

```
dotnet build -c Release
```

## Notes

- Close GSPro first. Only one program can open the adapter's COM port.
- Code list transfers need the main menu and a Pro 3.1 or 3.2 release
  (version 12Fh or newer), or a 2.0 - 2.4 at power-on (boot update link).
- Memory reads and writes need a running game; the game stops while a block
  is transferred (about 4 KB per second).
- Cancel stops between two commands, so the cartridge stays in step. A code
  list transfer runs to its end once it has started (about 15 seconds).
- After an error the app disconnects. Connect again to get back in step.
- The protocol is described in `../../PROTOCOL.md` ("Datel V3 commands").
