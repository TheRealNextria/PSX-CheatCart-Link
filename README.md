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

The same adapter and firmware also run **X-Link 95** (FCD) for the
**Xplorer / Xploder** cartridge; see [X-Link 95](#x-link-95-xplorer--xploder).

## Contents

| Folder / file | What |
|---|---|
| `gspro/` | GSPro, ready to use: `GSPro USB.exe`, `LPTUSB.dll`, `LPTUSB.ini` |
| `xlink95/` | X-Link 95: `XLUSB.dll`, `LPTUSB.ini` (patch your own `Xlink95.exe`) |
| `firmware/LPTUSB.hex` | Compiled firmware for the Pro Micro |
| `firmware/LPTUSB/LPTUSB.ino` | Firmware source (pin table at the top) |
| `shim/` | Source of `LPTUSB.dll` |
| `tools/patch_exe.py` | Turns `GSPro Modded.exe` into `GSPro USB.exe`, or `Xlink95.exe` into `Xlink95 USB.exe` |
| `tools/lpttest.ps1` | Test program for the wiring |
| `tools/analyse/` | Scripts that extract the addresses in `shim/gs_sites.h` from the exe |
| `tests/sim_firmware.cpp` | Simulation test of the firmware with an emulated cartridge |
| `PROTOCOL.md` | How GSPro talks to the cartridge (extracted from the exe) |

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
| 7 | D5 | PC → cartridge | 7 (X-Link only) |
| 8 | D6 | PC → cartridge | 8 (X-Link only) |
| 9 | D7 | PC → cartridge | 9 (X-Link only) |
| 10 | ACK | cartridge → PC | 10 |
| 11 | BUSY | cartridge → PC | 16 |
| 12 | PE | cartridge → PC | 14 |
| 13 | SLCT | cartridge → PC | 15 |
| 15 | ERROR (flag) | cartridge → PC | A0 |
| 17 | SELECT IN | PC → cartridge | A1 (X-Link only) |
| 18–25 | GND | | GND (no resistor) |

For GSPro only, pins 7, 8, 9 and 17 can be left out. Pins 1, 14 and 16 are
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

## X-Link 95 (Xplorer / Xploder)

X-Link 95 is FCD's freeware PC suite for the Xplorer cheat cartridge. It needs
the full wiring above (D0–D7 and pin 17).

1. Flash the firmware (the same `LPTUSB.hex` as for GSPro).
2. Patch the exe:
   `python tools/patch_exe.py Xlink95.exe "Xlink95 USB.exe"`
3. Put `xlink95/XLUSB.dll` and `xlink95/LPTUSB.ini` next to it.
4. Switch on the PlayStation and the Xplorer, start `Xlink95 USB.exe` and
   leave the port at **378**.

Tested with an Xplorer (firmware release 2.008) on Windows 11:

| Action | Speed |
|---|---|
| Download cheat list | about 6.7 KB/s (over the registers: about 0.2 KB/s) |
| Trainer "Begin" (reads ~2 MB of PlayStation RAM, game running) | about 3.3–3.6 KB/s, limited by the cartridge |

**Grab BMP** does not work with firmware 2.008: X-Link sends Freeze (`574Ch`)
and then `5714h`, which the cartridge never answers (also not over the
registers). According to psx-spx `5713h`/`5714h` are commands of newer
firmware, and `5714h` is a dummy in the Xplorer menu. The old manual's PCX
grab via the Xplorer image viewer belongs to an older X-Link.

How it works:

- X-Link has the C runtime linked in statically, so there is no MSVCRT
  import. `patch_exe.py` renames its only `WINMM.dll` import (`PlaySoundA`) to
  `XLUSB.dll` (same length); `XLUSB.dll` forwards `PlaySoundA` to winmm.
- `XLUSB.dll` (built from the same `shim/lptusb.c`) patches X-Link's own
  `_outp`/`_inp` (`0x4296c0`/`0x4296f0`) with a jump to the USB versions.
- X-Link stores its port under `HKEY_USERS\FCD\X-Link95`. Windows NT does not
  allow that, so X-Link would lose the port after connecting (port 0, "comms
  error" on every command). The DLL redirects it to `HKEY_CURRENT_USER\FCD\X-Link95`
  and creates `Comport=378` if it is missing.
- With `Fast=1` X-Link's byte functions go to the firmware commands `x`
  (send), `y` (receive a block) and `t` (the trainer's "turbo" memory read).
  See `PROTOCOL.md`.

## Building it yourself

On Linux or WSL:

```
sh firmware/build.sh      # arduino-cli with core arduino:avr
sh shim/build.sh          # gcc-mingw-w64-i686, writes gspro/LPTUSB.dll and xlink95/XLUSB.dll
g++ -std=c++17 -o /tmp/lptsim tests/sim_firmware.cpp && /tmp/lptsim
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

## Rights

GSPro / PSX Utilities is software by Datel. `MFC42.DLL` and `MSVCRT40.DLL` are
by Microsoft. The firmware, `LPTUSB.dll`, the scripts and the documentation in
this repository are new.
