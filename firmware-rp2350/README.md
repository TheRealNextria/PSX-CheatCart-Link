# LPTUSB firmware for the Waveshare RP2350-Plus

A port of `firmware/LPTUSB/LPTUSB.ino` (Pro Micro) to the Waveshare RP2350-Plus.
Same serial protocol plus the Comms Link command `C`. It answers `?` with
`LPTUSB8` (the Pro Micro answers `LPTUSB7`), so an app can tell whether `C` is
there. Shark Link and Xplorer Link accept `LPTUSB7` or higher, and the legacy
GSPro / GSCC / X-Link 95 shims only check for a minimum version. They all find
the adapter by sending `?` to every COM port, so the different USB ID does not
matter.

**Status:** tested on hardware with Shark Link (GameShark Pro 3.2) and Xplorer
Link (Xplorer): all functions work, with the adapter found automatically. The
code list download (58880 bytes) takes 2.0 s. The 3.3 V outputs are enough for
both cartridges. The Comms Link command `C` is tested with a Datel Equalizer
and a GameShark V2 (menu, memory card directory and save read, and memory read
through the in-game link).

## Wiring

Like the Pro Micro adapter: every signal line goes through a **330 Ω resistor**,
GND is connected directly. No level shifter.

![RP2350-Plus on the adapter PCB, upside down next to the DB25](RP2350.png)

| DB25 pin | Signal | Direction | RP2350-Plus |
|---|---|---|---|
| 2 | D0 | PC → cartridge | GP15 |
| 3 | D1 | PC → cartridge | GP14 |
| 4 | D2 | PC → cartridge | GP13 |
| 5 | D3 | PC → cartridge | GP12 |
| 6 | D4 (flag) | PC → cartridge | GP11 |
| 7 | D5 | PC → cartridge | GP10 (Xplorer only) |
| 8 | D6 | PC → cartridge | GP9 (Xplorer only) |
| 9 | D7 | PC → cartridge | GP8 (Xplorer only) |
| 10 | ACK | cartridge → PC | GP7 |
| 11 | BUSY | cartridge → PC | GP6 |
| 12 | PE | cartridge → PC | GP5 |
| 13 | SLCT | cartridge → PC | GP4 |
| 15 | ERROR (flag) | cartridge → PC | GP21 |
| 17 | SELECT IN | PC → cartridge | GP20 (Xplorer only) |
| 18–25 | GND | | GND (no resistor) |

This follows the adapter PCB: the board lies upside down next to the DB25, so
the column with DB25 pins 1–13 runs along GP15…GP0 (bottom to top) and the
column with pins 25–14 along GP16…VBUS. DB25 pins 1, 14 and 16 are not needed.
Other pins: change the pin table at the top of `LPTUSB_RP2350.ino`, and never
use GP26–GP29 for a status line or SELECT IN (ADC pins, not 5 V tolerant), nor
GP25 (on-board LED).

The on-board LED (GP25) is on while the firmware runs and blinks while
commands arrive and during a transfer (`PIN_ACT_LED`, `LED_BLINK_MS`,
`LED_HOLD_MS`). The second core drives it, so it does not affect the timing.

### 3.3 V and 5 V

- **PC → cartridge (data, SELECT IN):** the RP2350 drives 3.3 V. That is a valid
  "high" for TTL / HCT inputs (≥ 2.0 V). If a cartridge has CMOS (HC) inputs it
  may need ~3.5 V; then a 74HCT245 / 74HCT541 on 5 V for the outputs fixes it.
  This is the first thing to check on hardware.
- **Cartridge → PC (status lines):** the cartridge drives 5 V into the RP2350.
  RP2350 GPIOs are 5 V tolerant **only while the board is powered** (IOVDD on),
  and the 5 V rating is specified for the **A4 stepping** (check the marking on
  the chip). The 330 Ω resistor limits the current. So: **plug the adapter into
  USB before switching the console on, and switch the console off before
  unplugging the adapter.**
- In bidirectional mode (control bit 5, only used by `tools/lpttest.ps1`) the
  data pins become inputs with pull-ups, the same as on the Pro Micro.

### Short ACK pulses (Comms Link / Equalizer / V2)

The Pro Micro PCB catches ACK pulses shorter than 1 µs with a 74HC74. The
RP2350's GPIO edge detectors latch such pulses in hardware (IO_BANK0 INTR, also
with the interrupt disabled), so no flip-flop is needed. The firmware has
`ackEdges()` / `ackEdgesClear()` for this, but no command uses them yet.

### Comms Link (Equalizer / V2), experimental

Datel's older cartridges (tested: Equalizer, PCB REF1259) expect the ISA Comms
Link card: D0–D7 both ways, DB25 pin 10 = STB (PC → cartridge, high = byte
ready), pin 11 = ACK (a pulse of about 0.5 µs while the cartridge drives its
reply on D0–D7). Right after the pulse the cartridge starts its next exchange,
so STB has to drop at once; the card does that with a 74HC74. On the RP2350 a
PIO state machine does it: no extra parts, and the wiring above already has
pin 10 on GP7 and pin 11 on GP6 (D0–D7 must be 8 consecutive GPIOs).

`'C' byte tmo` exchanges one byte this way (tmo in ms, 0 = forever, abort with
1Bh) and returns 4 bytes: reply, status (1 = ok, 0 = timeout/abort, 3 = pins
not usable), and the ACK pulse length in ns (16 bit, little endian). In this
mode GP7 is an output; every other command gives the pins back to the normal
firmware. Only this firmware (`LPTUSB8`) has `C`; the Pro Micro (`LPTUSB7`)
does not.

Tested on hardware: the Equalizer menu (switch on) connects with `'i'` → `'d'`,
`'n'` → `'o'` on the first try; the ACK pulse measures about 490 ns.

## Timing

The GameShark needs the Pro Micro's slow pin access (see PROTOCOL.md, "Timing").
The RP2350 is much faster, so the Datel path (`X`, `B`, `S`) pauses on purpose:
`DATEL_PIN_US` (3 µs) after every data pin it changes, one pin at a time in the
order D0..D7 so the flag on D4 comes last, and `DATEL_SETTLE_US` (2 µs) between
seeing ERROR go high and reading the nibble. The Xplorer path (`x`, `y`, `t`)
sets all data pins at once.

## Building

In Linux or WSL, with arduino-cli and the Arduino-Pico core:

```
arduino-cli core install rp2040:rp2040 --additional-urls https://github.com/earlephilhower/arduino-pico/releases/download/global/package_rp2040_index.json
sh firmware-rp2350/build.sh      # writes firmware-rp2350/LPTUSB_RP2350.uf2
```

Board: `rp2040:rp2040:waveshare_rp2350_plus` (4 MB flash setting; also runs on
the 16 MB version).

Offline test (emulated GPIO, fake GameShark and Xplorer):

```
g++ -std=c++17 -O1 -o /tmp/sim2350 tests/sim_firmware_rp2350.cpp && /tmp/sim2350
```

## Flashing

Hold **BOOT**, plug in USB (or press RESET while holding BOOT), and copy
`LPTUSB_RP2350.uf2` to the `RP2350` drive that appears. Like the Pro Micro,
opening the COM port at 1200 baud restarts it into the bootloader, so the apps
use 115200.
