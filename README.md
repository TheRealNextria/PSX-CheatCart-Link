# GSPro LPTUSB: PS1 GameShark Pro V3 over USB on Windows 11

The old Datel software **GSPro v3.2 Modded** (PSX Utilities) talks to the
GameShark cartridge through the parallel port, using direct port access
(`_inp`/`_outp`). Windows 11 no longer allows that, and modern PCs have no
parallel port.

This project solves that with a cheap **Pro Micro (ATmega32u4)** that acts as
the parallel port:

```
GSPro USB.exe ──_inp/_outp──> LPTUSB.dll ──USB──> Pro Micro ──DB25──> cartridge
```

Tested with a **PS1 GameShark Pro V3.2** on Windows 11.

The same adapter and firmware also work with the **Xplorer / Xploder**
cartridge, through **Xplorer Link**: our own Windows program that replaces
FCD's X-Link 95. See [Xplorer Link](#xplorer-link-xplorer--xploder).

## Downloads

The [releases](https://github.com/TheRealNextria/psx-cheatcart-link/releases) page
has everything ready to use:

| File | What |
|---|---|
| `GSPro-USB.zip` | GSPro for the GameShark Pro, with `LPTUSB.dll` and `LPTUSB.ini` |
| `XplorerLink.zip` | Xplorer Link for the Xplorer / Xploder (needs the .NET 10 Desktop Runtime) |
| `LPTUSB.hex` | Compiled firmware for the Pro Micro |
| `LPTUSB.ino` | Firmware source, for the Arduino IDE |

## Contents

| Folder / file | What |
|---|---|
| `gspro/` | GSPro, ready to use: `GSPro USB.exe`, `LPTUSB.dll`, `LPTUSB.ini` |
| `xplorer/` | Xplorer Link: the Xplorer / Xploder program (C#, .NET 10) |
| `xlink95/` | Old: the X-Link 95 patch (`XLUSB.dll`). Not needed with Xplorer Link |
| `firmware/LPTUSB.hex` | Compiled firmware for the Pro Micro |
| `firmware/LPTUSB/LPTUSB.ino` | Firmware source (pin table at the top) |
| `shim/` | Source of `LPTUSB.dll` |
| `tools/patch_exe.py` | Turns `GSPro Modded.exe` into `GSPro USB.exe` |
| `tools/lpttest.ps1` | Test program for the wiring |
| `tools/analyse/` | Scripts that extract the addresses in `shim/gs_sites.h` from the exe |
| `tests/sim_firmware.cpp` | Simulation test of the firmware with an emulated cartridge |
| `PROTOCOL.md` | How GSPro and the Xplorer talk to the cartridge |

## What you need

- Pro Micro **5 V / 16 MHz** (ATmega32u4)
- A DB25 connector that fits the cartridge (the GameShark has a **male**
  connector, so you need a **female** DB25)
- 10 resistors of **330 Ω** (protection between the 5 V lines)
- A USB cable and some wire

## Wiring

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

For GSPro only, pins 7, 8, 9 and 17 can be left out. With them connected,
GSPro works too: the same adapter serves both cartridges. Pins 1, 14 and 16 are
never needed.

On the Pro Micro, pins 2–6 are next to each other on one side, and 10, 16, 14,
15 and A0 are next to each other on the other side. Used different pins? Then
change the pin table at the top of `LPTUSB.ino` and recompile.

## Installation

1. **Flash the firmware** (see below): `firmware/LPTUSB.hex` onto the Pro Micro.
2. **Test the wiring** (optional, without a cartridge): right-click
   `tools/lpttest.ps1` → *Run with PowerShell*.
   - Option 1: measure the data pins with a multimeter.
   - Option 2: connect pins 10, 11, 12, 13 and 15 to GND one at a time with a
     wire and check that the right value changes.
3. **GSPro**: copy the `gspro/` folder to a location of your choice.
4. **Start**: connect the cartridge, switch the PlayStation on, start
   `GSPro USB.exe`. Leave the parallel port in GSPro set to **LPT1**. The COM
   port of the Pro Micro is found automatically (`Port=auto` in `LPTUSB.ini`).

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

### Hidden Game Saves tab (memory cards)

GSPro has a **Game Saves** tab for copying saves between the PS1 memory card
and the PC (`.psx` files), but Datel hid it. To show it, **double-click the
invisible button in the bottom-left corner** of the *System Information* tab:

![Double-click the bottom-left corner of the System Information tab](docs/gamesaves-button.png)

The tab then appears next to the others (once per session). It offers
*Re-Read Card*, *Copy ->*, *<- Copy* and *Delete*. This feature has not been
tested with LPTUSB yet, so try it with a memory card that holds nothing
important.

## Settings (`LPTUSB.ini`)

| Setting | Default | Meaning |
|---|---|---|
| `Port` | `auto` | COM port of the Pro Micro, e.g. `COM5`, or `auto` |
| `Fast` | `1` | The Pro Micro does the handshake with the cartridge itself |
| `Block` | `1` | Receive and send in blocks (requires `Fast=1`) |
| `Log` | `0` | `1` = write every port access to `lptusb.log` |

If something does not work, first try `Block=0`, then `Fast=0` (everything as
individual port accesses, much slower). With `Log=1` you can see exactly what
happens.

## Speed

Measured with a GameShark Pro V3.2:

| Action | Byte by byte | Default (`Fast=1`, `Block=1`) |
|---|---|---|
| Download code list (86 KB) | ~90 s | **~21 s** |
| Upload code list (59 KB) | ~58 s | **~16 s** |
| Video/VRAM grab | | ~270 s |

## How it works

- `tools/patch_exe.py` changes only the name of the import DLL in
  `GSPro Modded.exe`: `MSVCRT.dll` becomes `LPTUSB.dll` (same length). The rest
  of the exe stays the same.
- `LPTUSB.dll` forwards all C runtime functions to the real `msvcrt.dll`,
  except `_inp` and `_outp`: those go over USB to the Pro Micro.
- Windows 11 refuses to read the BIOS address of LPT1; the DLL returns `0x378`
  there.
- For speed, the DLL recognises the loops in GSPro that exchange bytes, and
  lets the Pro Micro perform the whole handshake (or a whole block) itself
  instead of sending every port access over USB separately. See `PROTOCOL.md`.

## Xplorer Link (Xplorer / Xploder)

**Xplorer Link** (`xplorer/`) is our own Windows program for the Xplorer /
Xploder cheat cartridge. It replaces FCD's X-Link 95: no patched exe, no DLL
shim and no registry settings. It talks to the adapter directly and needs the
full wiring above (D0–D7 and pin 17) and firmware `LPTUSB7`.

Install:

1. Flash the firmware (the same `LPTUSB.hex` as for GSPro).
2. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
   if it is not on the PC yet.
3. Unzip `XplorerLink.zip` from the releases page and start `XplorerLink.exe`.
4. Switch on the PlayStation with the Xplorer and click **Connect**. The COM
   port of the Pro Micro is found automatically.

What it does:

- **Cheats**: download the cheat list, edit it (games, cheats, codes), and
  upload it again. Before an upload the ROM is backed up and afterwards read
  back and compared.
- **Test now**: write a cheat into the running game once, to try it before
  uploading. Encrypted Xplorer codes (keys 4–7) are decrypted first; the editor
  also shows the decoded codes.
- **Trainer search**: find the address of a value in the game (Begin, then
  Greater / Less / Equal / ...). The search is saved and can be resumed after a
  restart. Results go to the cheat list, the watch list, or are locked.
- **Watch list**: named addresses per game with their live value. **Lock
  Value** writes a value again 5 times a second, a trainer without uploading.
- **Mem Edit**: hex view of PS1 memory with auto refresh; double-click a byte
  to change it. Addresses are checked against the PS1 memory map, so a typo
  (for example a cheat code as an address) cannot hang the console.
- **Pause PSX**: freeze and continue the game. ROM backup and cartridge info.

Tested on Windows 11 with an Xplorer 2.008 and a 2.19 PRO. The cheat list can be read from
every release (1.x to 4.x, including the compressed lists of the FX / LIT carts) and uploaded to
all of them (uploading to 3.x / 4.x is not yet tested on hardware); see
[`xplorer/README.md`](xplorer/README.md). A full 2 MB
trainer "Begin" takes about 10 minutes (the cartridge sends about 3.5 KB/s);
the following steps read only the addresses that are left. Cancel stops after
the current 16 KB part, so the game always continues. See
[`xplorer/README.md`](xplorer/README.md) for the details and the command-line
tool, and `PROTOCOL.md` ("Xplorer protocol") for the protocol.

The old way, X-Link 95 with `xlink95/XLUSB.dll` and a patched `Xlink95.exe`,
still works with the same firmware, but is no longer needed.

## Building it yourself

On Linux or WSL:

```
sh firmware/build.sh      # arduino-cli with core arduino:avr
sh shim/build.sh          # gcc-mingw-w64-i686, writes gspro/LPTUSB.dll (and the old xlink95/XLUSB.dll)
g++ -std=c++17 -o /tmp/lptsim tests/sim_firmware.cpp && /tmp/lptsim
```

Xplorer Link (Windows, .NET 10 SDK):

```
dotnet build xplorer/XplorerLink.sln -c Release
```

Recreating `GSPro USB.exe` from an original `GSPro Modded.exe`:

```
python tools/patch_exe.py "GSPro Modded.exe" "gspro/GSPro USB.exe"
```

## Known limitations

- Tested: connecting, downloading and uploading codes, video grab.
- Not yet tested: memory cards (the hidden Game Saves tab) and cartridge
  upgrade (flashing).
- Only for V3 cartridges on the parallel port. Older boards with a
  "Comms Link" card do not work.
- Xplorer Link: tested with Xplorer firmware 2.008 only. Video grab is not
  supported by that firmware.

## Rights

GSPro / PSX Utilities is software by Datel. `MFC42.DLL` and `MSVCRT40.DLL` are
by Microsoft. X-Link 95 is software by FCD. The firmware, `LPTUSB.dll`, Xplorer Link, the
scripts and the documentation in this repository are new.
