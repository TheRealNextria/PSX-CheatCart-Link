# PSX CheatCart Link: PS1 cheat cartridges over USB on Windows 11

PlayStation cheat cartridges such as the **GameShark / Action Replay** (Datel)
and the **Xplorer / Xploder** (FCD / Blaze) connect to a PC through the
parallel port. Modern PCs have no parallel port, and Windows 11 no longer lets
programs access one directly.

This project replaces that link with a cheap **Pro Micro (ATmega32u4)** that
acts as the parallel port, plus two Windows programs of our own:

```
Shark Link / Xplorer Link ──USB──> Pro Micro (LPTUSB firmware) ──DB25──> cartridge
```

| Program | Cartridge | Folder |
|---|---|---|
| **Shark Link** | GameShark / Action Replay Pro 3.1 and 3.2 (Datel V3) | [`apps/shark-link`](apps/shark-link/README.md) |
| **Xplorer Link** | Xplorer / Xploder / X-Terminator, every release 1.x to 4.x | [`apps/xplorer-link`](apps/xplorer-link/README.md) |

One adapter with one firmware serves both cartridges. The original Datel GSPro
and FCD X-Link 95 also run on it through a DLL shim; see [Legacy](#legacy-gspro-usb-and-x-link-95).

## Downloads

The [releases](https://github.com/TheRealNextria/PSX-CheatCart-Link/releases)
page has everything ready to use:

| File | What |
|---|---|
| `SharkLink.zip` | Shark Link for the GameShark / Action Replay |
| `XplorerLink.zip` | Xplorer Link for the Xplorer / Xploder |
| `LPTUSB.hex` | Compiled firmware for the Pro Micro |
| `LPTUSB.ino` | Firmware source, for the Arduino IDE |
| `GSPro-USB.zip` | Legacy: Datel GSPro with the USB shim (release v1.1.0) |

Shark Link and Xplorer Link need the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
(Windows x64).

## Contents

| Folder / file | What |
|---|---|
| `firmware/` | Firmware for the Pro Micro: `LPTUSB.hex` and the source `LPTUSB/LPTUSB.ino` (pin table at the top) |
| `apps/shark-link/` | Shark Link (C#, .NET 10) |
| `apps/xplorer-link/` | Xplorer Link (C#, .NET 10) |
| `legacy/gspro-usb/` | Datel GSPro, patched to use the adapter: `GSPro USB.exe`, `LPTUSB.dll`, `LPTUSB.ini` |
| `legacy/xlink95-usb/` | The X-Link 95 shim: `XLUSB.dll`, `LPTUSB.ini` |
| `legacy/shim/` | Source of `LPTUSB.dll` and `XLUSB.dll` |
| `tools/lpttest.ps1` | Test program for the wiring |
| `tools/patch_exe.py` | Patches `GSPro Modded.exe` or `Xlink95.exe` to use the shim |
| `tools/xplorer_fcd_decrypt.py` | Decrypts a Blaze Xplorer `.FCD` ROM image |
| `tools/analyse/` | Scripts that extract the addresses in `legacy/shim/gs_sites.h` from GSPro |
| `tests/sim_firmware.cpp` | Simulation test of the firmware with an emulated cartridge |
| `PROTOCOL.md` | How the cartridges talk over the parallel port, and the firmware commands |

## The adapter

### What you need

- Pro Micro **5 V / 16 MHz** (ATmega32u4)
- A **female** DB25 connector (the cartridges have a male connector)
- 14 resistors of **330 Ω** (protection between the 5 V lines)
- A USB cable and some wire

### Wiring

Every signal line goes through a **330 Ω resistor**. GND is connected directly.

| DB25 pin | Signal | Direction | Pro Micro pin |
|---|---|---|---|
| 2 | D0 | PC → cartridge | 2 |
| 3 | D1 | PC → cartridge | 3 |
| 4 | D2 | PC → cartridge | 4 |
| 5 | D3 | PC → cartridge | 5 |
| 6 | D4 (flag) | PC → cartridge | 6 |
| 7 | D5 | PC → cartridge | 7 (Xplorer only) |
| 8 | D6 | PC → cartridge | 8 (Xplorer only) |
| 9 | D7 | PC → cartridge | 9 (Xplorer only) |
| 10 | ACK | cartridge → PC | 10 |
| 11 | BUSY | cartridge → PC | 16 |
| 12 | PE | cartridge → PC | 14 |
| 13 | SLCT | cartridge → PC | 15 |
| 15 | ERROR (flag) | cartridge → PC | A0 |
| 17 | SELECT IN | PC → cartridge | A1 (Xplorer only) |
| 18–25 | GND | | GND (no resistor) |

For the GameShark only, pins 7, 8, 9 and 17 can be left out. Pins 1, 14 and 16
are never needed.

On the Pro Micro, pins 2–6 are next to each other on one side, and 10, 16, 14,
15 and A0 are next to each other on the other side. Used different pins? Then
change the pin table at the top of `LPTUSB.ino` and recompile.

### Flashing the firmware

**With the Arduino IDE:** open `firmware/LPTUSB/LPTUSB.ino`, choose
Tools → Board → **Arduino Leonardo**, choose the COM port and click Upload.
If that fails, short RST to GND twice quickly and click Upload right away.

**With avrdude:** the bootloader is only active for 8 seconds after a reset.
Short RST to GND twice quickly (a new COM port briefly appears) and run this
right away, with the correct COM port:

```
avrdude -p atmega32u4 -c avr109 -P COM7 -b 57600 -D -U flash:w:LPTUSB.hex:i
```

### Testing the wiring

Optional, without a cartridge: right-click `tools/lpttest.ps1` →
*Run with PowerShell*.

- Option 1: measure the data pins with a multimeter.
- Option 2: connect pins 10, 11, 12, 13 and 15 to GND one at a time with a
  wire and check that the right value changes.

## Shark Link (GameShark / Action Replay)

**Shark Link** is our own replacement for Datel's GSPro. It talks to the
adapter directly: no patched exe, no DLL shim.

1. Flash the firmware and install the .NET 10 Desktop Runtime.
2. Unzip `SharkLink.zip` and start `SharkLink.exe`.
3. Switch on the PlayStation with the cartridge, stay in the cartridge's main
   menu and click **Connect**. The COM port is found automatically.

What it does:

- **Code list** download and upload for the Pro 3.1 / 3.2 releases (GameShark,
  Action Replay Pro, Pro Action Replay 3, Game Buster). Every upload first
  backs up the list on the cartridge, and reads it back afterwards to compare.
- **Code list editor** in the GSPro text format.
- **ROM dumps** (1.99 to Pro 3.2): open them, edit the list and save a new ROM
  image for a flash programmer.
- **Memory window**, **trainer search** and **Test now** in a running game.

Tested on a GameShark Pro 3.2: connecting, and downloading and uploading the
code list. The memory functions are not yet tested on hardware. Details,
the supported releases and the command-line tool are in
[`apps/shark-link/README.md`](apps/shark-link/README.md).

## Xplorer Link (Xplorer / Xploder)

**Xplorer Link** is our own replacement for FCD's X-Link 95. It needs the full
wiring above (D0–D7 and pin 17).

1. Flash the firmware and install the .NET 10 Desktop Runtime.
2. Unzip `XplorerLink.zip` and start `XplorerLink.exe`.
3. Switch on the PlayStation with the Xplorer and click **Connect**. The COM
   port is found automatically.

What it does:

- **Cheats**: download the cheat list, edit it and upload it again. Before an
  upload the ROM is backed up; afterwards it is read back and compared.
- **Test now**: write a cheat into the running game once. Encrypted codes
  (keys 4–7) are decrypted first.
- **Trainer search**, **watch list** with **Lock Value**, and **Mem Edit**
  (hex view of PS1 memory).
- **Grab**: save the screen as PNG or BMP (firmware 1.x–3.x via the Xplorer
  menu; 4.x not yet tested). **Freeze Frame** and **Pause PSX**.

Tested on Windows 11 with an Xplorer 2.008 and a 2.19 PRO. The cheat list can
be read from every release (1.x to 4.x, including the compressed lists of the
FX / LIT carts); uploading to 3.x / 4.x is not yet tested on hardware. Details
are in [`apps/xplorer-link/README.md`](apps/xplorer-link/README.md).

## Legacy: GSPro USB and X-Link 95

Before Shark Link and Xplorer Link, the original programs were made to work
through a DLL shim. They still work with the same firmware.

### GSPro USB

```
GSPro USB.exe ──_inp/_outp──> LPTUSB.dll ──USB──> Pro Micro ──DB25──> cartridge
```

1. Flash the firmware.
2. Copy `legacy/gspro-usb/` (or unzip `GSPro-USB.zip` from release v1.1.0).
3. Connect the cartridge, switch the PlayStation on and start
   `GSPro USB.exe`. Leave the parallel port in GSPro set to **LPT1**.

How it works:

- `tools/patch_exe.py` changes only the name of the import DLL in
  `GSPro Modded.exe`: `MSVCRT.dll` becomes `LPTUSB.dll` (same length).
- `LPTUSB.dll` forwards all C runtime functions to the real `msvcrt.dll`,
  except `_inp` and `_outp`: those go over USB to the Pro Micro.
- Windows 11 refuses to read the BIOS address of LPT1; the DLL returns `0x378`
  there.
- For speed, the DLL recognises the loops in GSPro that exchange bytes, and
  lets the Pro Micro perform the whole handshake (or a whole block) itself.
  See `PROTOCOL.md`.

Settings in `LPTUSB.ini`:

| Setting | Default | Meaning |
|---|---|---|
| `Port` | `auto` | COM port of the Pro Micro, e.g. `COM5`, or `auto` |
| `Fast` | `1` | The Pro Micro does the handshake with the cartridge itself |
| `Block` | `1` | Receive and send in blocks (requires `Fast=1`) |
| `Log` | `0` | `1` = write every port access to `lptusb.log` |

If something does not work, first try `Block=0`, then `Fast=0`.

Measured with a GameShark Pro V3.2:

| Action | Byte by byte | Default (`Fast=1`, `Block=1`) |
|---|---|---|
| Download code list (86 KB) | ~90 s | **~21 s** |
| Upload code list (59 KB) | ~58 s | **~16 s** |
| Video/VRAM grab | | ~270 s |

**Hidden Game Saves tab (memory cards).** GSPro has a *Game Saves* tab for
copying saves between the PS1 memory card and the PC (`.psx` files), but Datel
hid it. To show it, **double-click the invisible button in the bottom-left
corner** of the *System Information* tab:

![Double-click the bottom-left corner of the System Information tab](docs/gamesaves-button.png)

The tab then appears next to the others (once per session). This has not been
tested with the adapter yet, so try it with a memory card that holds nothing
important.

### X-Link 95

FCD's X-Link 95 (freeware) for the Xplorer, patched to use the adapter.

1. Flash the firmware.
2. Copy `legacy/xlink95-usb/` to a location of your choice.
3. Switch on the PlayStation with the Xplorer and start `Xlink95 USB.exe`.
   Leave the port at **378**.

`Xlink95 USB.exe` is the original `Xlink95.exe` (release of July 1999) with one
change: its `WINMM.dll` import is renamed to `XLUSB.dll`. To make it yourself
from the original:

```
python tools/patch_exe.py Xlink95.exe "Xlink95 USB.exe"
```

`XLinkWin.doc` is FCD's manual. Xplorer Link does everything X-Link 95 does,
so this is mainly kept for reference.

## Building it yourself

On Linux or WSL:

```
sh firmware/build.sh      # arduino-cli with core arduino:avr
sh legacy/shim/build.sh   # gcc-mingw-w64-i686, writes legacy/gspro-usb/LPTUSB.dll and legacy/xlink95-usb/XLUSB.dll
g++ -std=c++17 -o /tmp/lptsim tests/sim_firmware.cpp && /tmp/lptsim
```

Shark Link and Xplorer Link (Windows, .NET 10 SDK):

```
dotnet build apps/shark-link/SharkLink.sln -c Release
dotnet build apps/xplorer-link/XplorerLink.sln -c Release
```

Recreating `GSPro USB.exe` from an original `GSPro Modded.exe`:

```
python tools/patch_exe.py "GSPro Modded.exe" "legacy/gspro-usb/GSPro USB.exe"
```

## Known limitations

- Only V3 GameShark / Action Replay boards on the parallel port. Older boards
  with a "Comms Link" card (Equalizer, V2) do not work yet.
- Shark Link: the memory functions (memory window, trainer search, Test now)
  are not yet tested on hardware.
- Xplorer Link: uploading to 3.x / 4.x and Grab on 4.x are not yet tested on
  hardware.
- GSPro USB: memory cards (the hidden Game Saves tab) and cartridge upgrade
  (flashing) are not yet tested.

## Rights

GSPro / PSX Utilities is software by Datel. `MFC42.DLL` and `MSVCRT40.DLL` are
by Microsoft. X-Link 95 is software by FCD. The firmware, Shark Link, Xplorer
Link, the DLL shims, the scripts and the documentation in this repository are
new.
