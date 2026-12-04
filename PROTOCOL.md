# Datel V3 parallel port protocol (extracted from GSPro)

Found by disassembling `GSPro Modded.exe` (Datel PSX Utilities 1.05). Addresses
refer to that exe.

## Two connection modes

| Mode | Flag `0x41df18` | Hardware | Port |
|---|---|---|---|
| 0 | `0` | **V3 cartridge via parallel port** | LPT base from BIOS (`0x408`) |
| 1 | `1` | Old V2 boards via ISA "Comms Link" card | `0x300`/`0x310`/`0x320`/`0x330` |

For a V3 cartridge only mode 0 matters.

## Port address (important for Windows 11)

`0x40ab50` reads the LPT1 address with `ReadProcessMemory(GetCurrentProcess(), 0x408, buf, 2)`
from the BIOS data area. On Windows 11 this fails (tested: `ok=0`), so the address
ends up random. **LPTUSB.dll intercepts this call and returns `0x378`.**
Data = base, status = base + 1. Control (base + 2) is never used in mode 0.

## Lines used

| DB25 | Signal | Direction | Function |
|---|---|---|---|
| 2–5 | D0–D3 | PC → cartridge | nibble |
| 6 | D4 | PC → cartridge | "valid" flag from the PC |
| 15 | ERROR | cartridge → PC | "valid" flag from the cartridge (status bit 3) |
| 13 | SLCT | cartridge → PC | nibble bit 0 (status bit 4) |
| 12 | PE | cartridge → PC | nibble bit 1 (status bit 5) |
| 10 | ACK | cartridge → PC | nibble bit 2 (status bit 6) |
| 11 | BUSY | cartridge → PC | nibble bit 3 (status bit 7, inverted by the PC hardware; GSPro undoes that with `xor 0x80`) |
| 18–25 | GND | | |

D5–D7 are always written as 0. The control lines (1, 14, 16, 17) are not used.

> This differs from the problemkaputt pinout (which describes older boards with
> a Comms Link). On the V3, pins 12, 13 and 15 are required.

## Nibble exchange (`0x40abfb`)

Full duplex: every nibble the PC sends returns a nibble.

```
out(data, (n & 0x0F) | 0x10)          ; nibble + flag
wait until status bit3 (pin 15) = 1   ; cartridge has its nibble ready
in(status) -> reply = ((s & 0xF0) ^ 0x80) >> 4
out(data, 0)                          ; clear flag
wait until status bit3 (pin 15) = 0
```

Variants with a timeout: `0x40aca1` (100 attempts) and `0x40ade1` (100 × `Sleep(1)`).
Wait loops without a timeout are aborted via `_kbhit()`.

## Byte (`0x40b00f`)

Two nibbles, **high nibble first**: `reply = (exchange(b >> 4) << 4) | exchange(b & 0x0F)`.

32-bit values (`0x40b2fc`, `0x40b33a`) are sent as 4 bytes, **MSB first**.

## Connecting (`0x40b13a`, `0x40b061`)

1. Synchronise: send nibble `3` (with timeout) until the cartridge responds.
2. Send `'G'` (0x47) until the reply is `'g'` (0x67).
3. Send `'T'` (0x54); expect `'t'` (0x74).

This is the same scheme as the Datel/Interact N64 GameShark (compare hcs64/gs_libusb).

## Timing

GSPro does not use a clock (no `GetTickCount`/`timeGetTime`). Timeouts are
counters, sometimes with `Sleep(1)`. A slower link (USB, ~1 ms per read)
therefore causes no false timeouts. It only makes things slower.

The opposite is not true: **the firmware must not be too fast** on the cartridge
side. The firmware's nibble exchange (`'X'`, `'B'`, `'S'`) uses `digitalRead`
and `digitalWrite`, one pin after the other (D0..D7, so the flag on D4 comes
after the nibble). That gives a few microseconds between the steps, about what a
PC's parallel port does. With the fast port-register access that the Xplorer
commands use, the GameShark (Pro 3.2) connected, but the code list download
stalled after the first command and uploads failed. With the slow access it
works, also in block mode. Keep the V3 path slow; the Xplorer path (`'x'`, `'y'`,
`'t'`) can stay fast.

## Fast mode (`Fast=1`, default)

With individual register access a nibble costs 3–4 USB reads, so a byte takes
about 6–8 ms. LPTUSB.dll therefore redirects GSPro's two byte functions to the
firmware command `'X' byte tmo`: the Pro Micro performs both nibble handshakes
itself and returns `reply, ok`. That is 1 USB round trip per byte.

| GSPro function | Original behaviour | Redirected to |
|---|---|---|
| `0x40b00f` (125 call sites) | waits forever (`_kbhit` aborts) | `'X' b 0` (forever; the DLL aborts after 30 s with `0x1B`) |
| `0x40b0fa` (while connecting) | short timeout (100 attempts) | `'X' b 5` (5 ms per step) |

- If GSPro is in mode 1 (ISA Comms Link), the redirect simply calls the
  original comms routine (`0x40af4d` / `0x40afa1`).
- The DLL first checks the first 11 bytes of both functions. With a different
  exe nothing is patched.
- Single nibble calls during synchronisation (`0x40aca1`) still go through the
  registers. That is only a handful of times per connection.
- `Fast=0` in `LPTUSB.ini` disables this (everything through the registers).

## Block mode (`Block=1`, default, firmware LPTUSB4)

The DLL uses the **return address** to recognise which loop in GSPro is calling
`0x40b00f`.

**Receive** (`'B' lo hi` → n data bytes + 1 status byte): loops that keep sending
`0` and store the reply. The DLL reads the loop counter from GSPro's stack frame
(via the frame pointer), fetches up to 4096 bytes at once, and then returns them
one by one.

| Return address | Counter | What |
|---|---|---|
| `0x40a09a`, `0x41544d` | `[ebp+0xC]` (counting down) | to file (`fputc`) |
| `0x40327b`, `0x403229`, `0x4077dd`, `0x40bfad`, `0x410773` | `[ebp+a] - [ebp+b]` | to buffer / skip |
| `0x406abf`, `0x406b49` | `0x40` / `0x14` minus index | fixed length |

**Send** (`'S' lo hi data…`, max 256, no reply): loops that ignore the reply
(`add esp,4` and jump back). The DLL collects the bytes and sends them as one
block. Before any other port access the buffer is flushed first, so the order
is always preserved.

| Return address | What |
|---|---|
| `0x4094fe`, `0x409c01` | file → cartridge, checksum `& 0xFFF` (code list) |
| `0x40a1e8`, `0x403048` | file → cartridge |
| `0x406a66`, `0x407762`, `0x407bd6`, `0x407e81`, `0x408297`, `0x407f58` | names / buffers |

**Grab Video Image** (`0x408b89`) fetches the whole VRAM (1024 × 512). Per row,
`x < width` pixels of 2 bytes (16 bit) or 3 bytes (24 bit); only for 24 bit are
they followed by 64 × 2 padding bytes (`cmp [ebp+0x14],0x18 / jne 0x408d4a`).
These 7 call sites form one group; the DLL fetches the rest of the row as a
block each time.

**All send sites** are found automatically with
`tools/analyse/gen_sites_h.py` → `legacy/shim/gs_sites.h` (52 sites + 9 callers of the
32-bit send function `0x40b2fc`). The cartridge upgrade (`0x40e000`–`0x40ffff`)
is deliberately skipped; the DLL also checks a few stack frames up for that.

Measured: ~258 µs per byte in both directions (4096 bytes in 1055 ms; a VRAM row
of 2048 bytes in 528 ms).

## Datel V3 commands

Found in GSPro (`GSPro USB.exe`) and checked against the cartridge's own code
(GameShark Pro 3.2 ROM). Every command starts with the handshake of
`0x40b061`: send `'G'` until the reply is `'g'`, then `'T'`, reply `'t'`. Then
one command byte. Every byte is an exchange: the reply to a byte is the byte the
cartridge sends at the same time. 32-bit values go MSB first (`0x40b542`).

| Cmd | Where | What |
|---|---|---|
| `65h` | both | `0` -> `1` = main menu, `2` = in a game (in a game the game then continues) |
| `66h` | menu | `0` x 4 -> console (`'P'`), cartridge type (1 = GameShark US), version (GSPro adds 100h), text length; then the text |
| `7Dh` | menu | download the code list: len32, len data bytes (PC sends 0), sum32 (sum of the bytes) |
| `7Ch` | menu | upload the code list: PC sends len32, the data, sum32; then `0` -> `2` once the flash is written, or `1` when the sum does not match (the flash is not written, but the list is in RAM, so a `7Dh` read-back still matches) |
| `01h` | game | read memory: blocks of (addr32, len32, len bytes) until (0, 0); then the 8-bit sum is exchanged (PC sends its sum, the reply is the cartridge's) |
| `02h` | game | write memory: the same, PC -> cartridge |
| `64h` | game | leave the comms handler; the game continues (GSPro sends it after `01h` / `02h`) |

GSPro refuses `7Ch` / `7Dh` when `66h` reports a version below 131h. The code
list is at most 86016 bytes; its format is in `apps/shark-link/README.md`.

`66h` sends 2Ch (GameShark Pro 3.0), 2Dh (Action Replay Pro France 3.0), 2Fh
(GameShark Pro 3.1) or 31h (every 3.2 release) as the version byte, and the
type 1 (GameShark), 2 (Action Replay UK), 3 (Pro Action Replay 3 Japan),
4 (Game Buster Germany) or 5 (Action Replay France). All 3.1 and 3.2 menu
programs handle `7Ch` / `7Dh` with the same code; the GameShark Pro 3.0 menu
only has `65h`, `66h`, `67h` and `72h`, the Action Replay Pro France 3.0 menu
stops at `7Bh`, and the 2.41 / 2.42 / 2.8x menus have no `'G'` handshake. Shark Link therefore allows code list transfers
from version 12Fh. Releases 1.99 to 2.4 use an older link (the PC puts `'I'` or
`'i'` on the port, the cartridge exchanges `'D'`, then `'O'` and wants `'N'`,
then gets a command 1..9 by exchanging AAh); Shark Link does not support it.

In a game the cartridge answers reads of its own ROM (1F000000h..1F03FFFFh)
and of the kernel RAM (80000000h..8000FFFFh) with RAM from 80010000h (in-game
handler at 1F0070A0h in the Pro 3.2 ROM). The main menu has no memory read, so
the ROM cannot be read over the cable.

Shark Link (`apps/shark-link/`) uses the firmware commands as follows: `'X'` per byte
with a 250 ms step timeout, sent in batches of 512 without waiting for each
reply (an abort byte 1Bh cannot pass commands that wait in the firmware's
buffer, so a timeout per step is needed), `'B'` for the data of `7Dh` and `01h`,
and one `'X'` without timeout (abortable) for the reply after the flash write.
Getting in step (`0x40b13a`): one nibble handshake through the registers, then
byte 3 with a 5 ms timeout, until the reply is `'g'` or `'t'`.

## Tests

`tests/sim_firmware.cpp` compiles the firmware on the PC with an emulated
Arduino and a fake cartridge. It tests all 256 byte values in fast mode,
register mode with GSPro's own decoding, block receive and send, the timeout
and aborting:

```
g++ -std=c++17 -o /tmp/lptsim tests/sim_firmware.cpp && /tmp/lptsim
```

# Xplorer protocol (extracted from X-Link 95)

Found by disassembling `Xlink95.exe` (FCD X-Link for Windows, 1999).
Addresses refer to that exe.

## Port

Base from the registry value `Comport` (`378` or `3BC`). Data = base,
status = base + 1, control = base + 2. Control is only ever written as `0x00`
or `0x08`, i.e. only **SELECT IN** (pin 17, inverted by the PC hardware) is
used.

## Status decoding (table at `0x4a2044`, built at `0x412d40`)

| Bit | Line | DB25 |
|---|---|---|
| 0 | SLCT | 13 |
| 1 | PE | 12 |
| 2 | BUSY (pin level) | 11 |
| 3 | ACK = strobe from the cartridge | 10 |

ERROR (pin 15) is not used. In rest the cartridge shows value 4.

## Sending a byte (`0x4130b0`)

```
out(data, byte)            ; all 8 bits
out(control, 0x00)         ; SELECT IN high
wait until ACK = 1
out(control, 0x08)         ; SELECT IN low
wait while status == 8
```

## Receiving a byte (`0x4157e0`, block version `0x415240`)

Three steps of 3 bits, ACK as strobe, SELECT IN as the PC's acknowledge:

```
wait ACK = 1; s1 = bits; out(control, 0x00); if !(s1 & 4) fail (start marker)
wait ACK = 0; s2 = bits; out(control, 0x08)
wait ACK = 1; s3 = bits; out(control, 0x00)
wait ACK = 0;            out(control, 0x08)
if cartridge version > 2: wait while status == 1
byte = (s1 & 3) << 6 | s2 << 3 | s3
```

`0x415240` receives n bytes into a buffer and returns a 16-bit sum.
Commands are 16-bit IDs `57xxh` sent MSB first with `0x4130b0` (X-Link's
`0x412de0` sends the `57h`), followed by 32-bit arguments MSB first. The
psx-spx "Cheat Devices" page lists them, for example `5747h` GetMem,
`574Ch` Freeze, `5752h` Unfreeze, `5754h` TurboGetMem, `5713h` GetVram.

## Turbo read (`0x413740`, command `5754h`)

Used by the trainer. After `57h 54h addr32 len32`:

```
out(data, 00h); wait until status == 4
out(data, ECh); wait until status != 4
ack = 0
per byte:
  out(data, 01h); ack ^= 1; wait until ACK == ack; b  = (bits & 3) << 6
  out(data, 02h); ack ^= 1; wait until ACK == ack; b |= (bits & 7) << 3
  out(data, 04h); ack ^= 1; wait until ACK == ack; b |= bits & 7
out(data, 01h); exchange sum (2 x send byte + receive byte); out(data, 00h)
receive 'O', 'K'
```

The ACK phase continues from byte to byte. The cartridge answers each step
after about 100 µs (in game), so this runs at about 3.5 KB/s.

## Timing

X-Link's own delay function (`0x401bf0`) is an empty `ret`, and timeouts are
checked against the clock only every 10000 polls, so a slow link causes no
false timeouts.

## Fast mode (firmware LPTUSB7)

| X-Link function | Redirected to |
|---|---|
| `0x4130b0` send byte | `'x' byte tmo`, no reply (pipelined) |
| `0x4157e0` receive byte | `'y' 1 0 flags 0` |
| `0x415240` receive n bytes | `'y' lo hi flags 0`, up to 4096 per command |
| `0x4156c0` VRAM tile (32 x 32 pixels, 800h bytes) | `'x'` × 10 + `'y'` 800h |
| `0x413740` turbo read (trainer) | `'t' lo hi start 0`, up to 4096 per command |

A send timeout is remembered by the firmware and reported by the next `'y'`.
On a timeout the DLL calls X-Link's own comms-error routine (`0x410870`). The
DLL checks the first 8 bytes of each function before patching it.
