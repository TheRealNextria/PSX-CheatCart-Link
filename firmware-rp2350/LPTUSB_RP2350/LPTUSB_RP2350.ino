/*
  LPTUSB for the Waveshare RP2350-Plus (RP2350, 3.3 V)
  Port of firmware/LPTUSB/LPTUSB.ino (Pro Micro) with the same serial
  protocol and the same ID ("LPTUSB7"), so Shark Link, Xplorer Link and the
  legacy GSPro / GSCC / X-Link 95 shims work unchanged.
  Core: Arduino-Pico (earlephilhower), see firmware-rp2350/build.sh.

  The PC sends commands over the virtual COM port:
    'W' reg val   write register (0 = data, 2 = control)       -> no reply
    'R' reg       read register (0 = data, 1 = status, 2 = control) -> 1 byte
    '?'           identification                               -> "LPTUSB7\n"
    'Z'           reset everything to the initial state
    'X' byte tmo  Datel V3 nibble exchange of 1 byte. tmo = timeout per step
                  in ms, 0 = forever (abort with byte 0x1B)    -> reply, ok(1)/timeout(0)
    'B' lo hi     block receive: send a 0 n times, collect the replies
                                                               -> n data bytes + 1 status byte
    'S' lo hi d.. block send of n (max 256) bytes, replies ignored -> no reply
    'x' byte tmo  Xplorer send, tmo in 100 ms units (0 = 5 s)  -> no reply
    'y' lo hi flags tmo  Xplorer receive of n bytes           -> n data bytes + 1 status byte
    't' lo hi flags tmo  Xplorer turbo receive of n bytes     -> n data bytes + 1 status byte
  See PROTOCOL.md and the comments in firmware/LPTUSB/LPTUSB.ino.

  WIRING: every signal line goes straight from a GPIO through a 330 ohm
  resistor to the DB25, exactly like the Pro Micro adapter; see
  firmware-rp2350/README.md. The 5 V the cartridge puts on the status lines is
  only safe on an RP2350 of stepping A4 or later (5 V tolerant GPIO while the
  board is powered) and never on GP26..GP29 (ADC pins). Plug the adapter into
  USB before switching the console on.

  ============================================================
  PIN TABLE: GPIO numbers (GPn). NC = not connected.
  ============================================================
*/

#ifndef LPTUSB_SIM
#include <hardware/gpio.h>
#include <hardware/structs/io_bank0.h>
#endif

#define NC -1

// Layout of the adapter PCB: the board lies upside down next to the DB25, so
// DB25 pins 2..13 (one column) run along GP15..GP4, and DB25 pins 15 and 17
// (the other column) are next to GP21 and GP20.

// Data lines D0..D7 (DB25 pin 2..9)
const int8_t PIN_DATA[8] = { 15, 14, 13, 12, 11, 10, 9, 8 };

// Status lines (inputs)
const int8_t PIN_ACK   = 7;   // DB25 pin 10  nibble bit 2
const int8_t PIN_BUSY  = 6;   // DB25 pin 11  nibble bit 3
const int8_t PIN_PE    = 5;   // DB25 pin 12  nibble bit 1
const int8_t PIN_SLCT  = 4;   // DB25 pin 13  nibble bit 0
const int8_t PIN_ERROR = 21;  // DB25 pin 15  "valid" flag

// Control lines, driven "open collector": low = pull to GND, high = release
// (internal pull-up). Only SELECT IN is used (Xplorer).
// Free for STROBE / AUTOFD / INIT if ever needed: GP0..GP3, GP16..GP19, GP22.
const int8_t PIN_STROBE = NC; // DB25 pin 1
const int8_t PIN_AUTOFD = NC; // DB25 pin 14
const int8_t PIN_INIT   = NC; // DB25 pin 16
const int8_t PIN_SELIN  = 20; // DB25 pin 17

// Level reported for status lines that are NC (open pin with pull-up = 1)
const uint8_t NC_LEVEL_ACK   = 1;
const uint8_t NC_LEVEL_BUSY  = 1;
const uint8_t NC_LEVEL_PE    = 1;
const uint8_t NC_LEVEL_SLCT  = 1;
const uint8_t NC_LEVEL_ERROR = 1;

// Datel V3 timing. The Pro Micro's digitalWrite / digitalRead take a few
// microseconds each, and the GameShark needs that (with fast port access its
// code list download stalled, see PROTOCOL.md "Timing"). The RP2350 is far
// faster, so the Datel path ('X', 'B', 'S') waits on purpose:
//   DATEL_PIN_US    after every data pin it changes (D0..D7 one by one, so
//                   the flag on D4 comes after the nibble)
//   DATEL_SETTLE_US between seeing ERROR go high and reading the nibble
const uint8_t DATEL_PIN_US    = 3;
const uint8_t DATEL_SETTLE_US = 2;

// ============================================================

static uint8_t dataLatch = 0x00;
static uint8_t ctrlLatch = 0x0C;    // INIT high (inactive), SELECT IN low (Xplorer idle)
static bool    dataIsInput = false;
static uint32_t dataMask;            // GPIO mask of the data pins

static void initPins() {
  dataMask = 0;
  for (uint8_t i = 0; i < 8; i++)
    if (PIN_DATA[i] != NC) dataMask |= 1u << PIN_DATA[i];
  const int8_t all[] = { PIN_DATA[0], PIN_DATA[1], PIN_DATA[2], PIN_DATA[3],
                         PIN_DATA[4], PIN_DATA[5], PIN_DATA[6], PIN_DATA[7],
                         PIN_ACK, PIN_BUSY, PIN_PE, PIN_SLCT, PIN_ERROR,
                         PIN_STROBE, PIN_AUTOFD, PIN_INIT, PIN_SELIN };
  for (uint8_t i = 0; i < sizeof(all); i++) {
    if (all[i] == NC) continue;
    gpio_init(all[i]);                  // SIO, input, output latch 0
    gpio_pull_up(all[i]);
  }
}

static inline uint8_t level(int8_t pin, uint8_t ncLevel) {
  return pin == NC ? ncLevel : (gpio_get(pin) ? 1 : 0);
}

// Comms Link / Equalizer / V2 boards give ACK pulses shorter than 1 us, which
// the Pro Micro PCB catches with a 74HC74. On the RP2350 the GPIO edge
// detectors (IO_BANK0 INTR, latched even with the interrupt disabled) do the
// same. Not used by any LPTUSB7 command yet; ackEdges() returns
// GPIO_IRQ_EDGE_FALL / GPIO_IRQ_EDGE_RISE bits seen since ackEdgesClear().
[[maybe_unused]] static inline uint32_t ackEdges() {
#ifndef LPTUSB_SIM
  if (PIN_ACK == NC) return 0;
  return (io_bank0_hw->intr[PIN_ACK / 8] >> (4 * (PIN_ACK % 8))) &
         (GPIO_IRQ_EDGE_FALL | GPIO_IRQ_EDGE_RISE);
#else
  return 0;
#endif
}

static inline void ackEdgesClear() {
#ifndef LPTUSB_SIM
  if (PIN_ACK != NC) gpio_acknowledge_irq(PIN_ACK, GPIO_IRQ_EDGE_FALL | GPIO_IRQ_EDGE_RISE);
#endif
}

// open-collector output: high = release (pull-up), low = pull to GND
static void setOC(int8_t pin, bool high) {
  if (pin == NC) return;
  if (high) {
    gpio_set_dir(pin, GPIO_IN);
  } else {
    gpio_put(pin, 0);
    gpio_set_dir(pin, GPIO_OUT);
  }
}

// all data pins at the same moment
static void writeDataPins() {
  uint32_t v = 0;
  for (uint8_t i = 0; i < 8; i++)
    if (PIN_DATA[i] != NC && ((dataLatch >> i) & 1)) v |= 1u << PIN_DATA[i];
  gpio_put_masked(dataMask, v);
}

static void applyDataDirection() {
  bool wantInput = (ctrlLatch & 0x20) != 0;
  if (wantInput == dataIsInput) return;
  dataIsInput = wantInput;
  if (!wantInput) writeDataPins();      // set the levels before driving
  for (uint8_t i = 0; i < 8; i++) {
    int8_t p = PIN_DATA[i];
    if (p == NC) continue;
    gpio_set_dir(p, wantInput ? GPIO_IN : GPIO_OUT);
  }
}

static void writeControl(uint8_t v) {
  ctrlLatch = v;
  // Standard LPT: bit0 STROBE, bit1 AUTOFD, bit3 SELIN are inverted; bit2 INIT is not.
  setOC(PIN_STROBE, !(v & 0x01));
  setOC(PIN_AUTOFD, !(v & 0x02));
  setOC(PIN_INIT,    (v & 0x04));
  setOC(PIN_SELIN,  !(v & 0x08));
  applyDataDirection();
}

static void writeData(uint8_t v) {
  dataLatch = v;
  if (!dataIsInput) writeDataPins();
}

static uint8_t readData() {
  if (!dataIsInput) return dataLatch;
  uint8_t v = 0;
  for (uint8_t i = 0; i < 8; i++) {
    if (level(PIN_DATA[i], 1)) v |= (1 << i);
  }
  return v;
}

static uint8_t readStatus() {
  uint8_t s = 0x07;                                    // bits 0..2 unused
  if (level(PIN_ERROR, NC_LEVEL_ERROR)) s |= 0x08;
  if (level(PIN_SLCT,  NC_LEVEL_SLCT))  s |= 0x10;
  if (level(PIN_PE,    NC_LEVEL_PE))    s |= 0x20;
  if (level(PIN_ACK,   NC_LEVEL_ACK))   s |= 0x40;
  if (!level(PIN_BUSY, NC_LEVEL_BUSY))  s |= 0x80;     // BUSY is inverted
  return s;
}

static uint8_t readRegister(uint8_t reg) {
  switch (reg) {
    case 0: return readData();
    case 1: return readStatus();
    case 2: return ctrlLatch | 0xC0;
    default: return 0xFF;
  }
}

static void writeRegister(uint8_t reg, uint8_t v) {
  if (reg == 0) writeData(v);
  else if (reg == 2) writeControl(v);
  // status (1) is read-only
}

static void resetState() {
  // status inputs with pull-up, like a real parallel port
  const int8_t inputs[] = { PIN_ACK, PIN_BUSY, PIN_PE, PIN_SLCT, PIN_ERROR };
  for (uint8_t i = 0; i < sizeof(inputs); i++)
    if (inputs[i] != NC) { gpio_set_dir(inputs[i], GPIO_IN); gpio_pull_up(inputs[i]); }

  dataLatch = 0x00;
  dataIsInput = true;          // force applyDataDirection to set the pins
  // 0Ch like a PC parallel port after boot. SELECT IN must be low: high is the
  // Xplorer's "byte ready", and a cartridge that sees it waits for a byte that
  // never comes (phantom byte, or a black screen after a console reset).
  ctrlLatch = 0x0C;
  writeControl(ctrlLatch);     // set control lines, data as output
  writeDataPins();
  ackEdgesClear();
}

// ---- Datel V3 nibble exchange, same steps as GSPro ----
// tmo = timeout per wait step in ms. 0 = wait forever (like GSPro 0x40abfb),
// can be aborted by the PC sending byte 0x1B.
static bool aborted;

// Only the pins whose level changes are written, one after the other in the
// order D0..D7 with DATEL_PIN_US between them, so the flag on D4 comes after
// the nibble (same order as the Pro Micro firmware).
static void writeDataSlow(uint8_t v) {
  uint8_t diff = dataLatch ^ v;
  dataLatch = v;
  if (dataIsInput) return;
  for (uint8_t i = 0; i < 8; i++) {
    if (((diff >> i) & 1) && PIN_DATA[i] != NC) {
      gpio_put(PIN_DATA[i], (v >> i) & 1);
      delayMicroseconds(DATEL_PIN_US);
    }
  }
}

static bool waitError(uint8_t want, uint8_t tmo) {
  uint32_t t = millis();
  uint8_t poll = 0;
  while (level(PIN_ERROR, NC_LEVEL_ERROR) != want) {
    if (tmo) {
      if (millis() - t >= tmo) return false;
    } else if (++poll == 0 && Serial.available() && Serial.peek() == 0x1B) {
      Serial.read();
      aborted = true;
      return false;
    }
  }
  return true;
}

static uint8_t nibbleIn() {
  return (level(PIN_SLCT, 1) << 0) | (level(PIN_PE, 1) << 1) |
         (level(PIN_ACK, 1) << 2)  | (level(PIN_BUSY, 1) << 3);
}

// Behaves like GSPro 0x40aca1: on a timeout in the first wait step, continue anyway;
// on a timeout in the second wait step, the nibble is 0.
static uint8_t exchangeNibble(uint8_t out, uint8_t tmo, bool *ok) {
  writeDataSlow((out & 0x0F) | 0x10);   // nibble + flag
  if (!waitError(1, tmo)) *ok = false;
  if (aborted) { writeDataSlow(0); return 0; }
  delayMicroseconds(DATEL_SETTLE_US);   // let the nibble lines settle
  uint8_t v = nibbleIn();
  writeDataSlow(0);                     // clear flag
  if (!waitError(0, tmo)) { *ok = false; v = 0; }
  return v;
}

static void exchangeByte(uint8_t b, uint8_t tmo) {
  bool ok = true;
  aborted = false;
  uint8_t hi = exchangeNibble(b >> 4, tmo, &ok);
  uint8_t lo = aborted ? 0 : exchangeNibble(b & 0x0F, tmo, &ok);
  Serial.write((uint8_t)((hi << 4) | lo));
  Serial.write((uint8_t)((ok && !aborted) ? 1 : 0));
}

// Block receive: send a 0 n times and keep the replies. Returns exactly n data
// bytes (padded with 0 after an abort), then 1 status byte: 1 = ok, 0 = aborted.
static void receiveBlock(uint16_t n) {
  uint8_t chunk[64];
  uint8_t fill = 0;
  bool ok = true;
  aborted = false;
  for (uint16_t i = 0; i < n; i++) {
    uint8_t v = 0;
    if (!aborted) {
      uint8_t hi = exchangeNibble(0, 0, &ok);
      uint8_t lo = aborted ? 0 : exchangeNibble(0, 0, &ok);
      v = (uint8_t)((hi << 4) | lo);
    }
    chunk[fill++] = v;
    if (fill == sizeof(chunk)) { Serial.write(chunk, fill); fill = 0; }
  }
  if (fill) Serial.write(chunk, fill);
  Serial.write((uint8_t)((ok && !aborted) ? 1 : 0));
}

// Block send: exchange n bytes and ignore the replies. The whole payload is
// read first, so a 0x1B in the data is not taken as "abort". No reply.
static int waitByte();
static uint8_t sendBuf[256];

static void sendBlock(uint16_t n) {
  for (uint16_t i = 0; i < n; i++) {
    int c = waitByte();
    if (c < 0) return;                  // incomplete payload: do nothing
    sendBuf[i] = (uint8_t)c;
  }
  aborted = false;
  for (uint16_t i = 0; i < n && !aborted; i++) {
    bool ok = true;
    exchangeNibble(sendBuf[i] >> 4, 0, &ok);
    if (!aborted) exchangeNibble(sendBuf[i] & 0x0F, 0, &ok);
  }
}

// ---- Xplorer (X-Link 95), extracted from Xlink95.exe ----
// PC -> cartridge: byte on D0..D7, handshake with SELECT IN (control bit 3).
// cartridge -> PC: 3 bits per step on SLCT (bit0), PE (bit1), BUSY (bit2),
//                  ACK is the cartridge's strobe.
// Control is written exactly as X-Link does: 0x00 or 0x08.
static uint8_t xerr;                    // sticky: an 'x' timed out

static inline uint8_t xAck() { return level(PIN_ACK, NC_LEVEL_ACK); }
static inline uint8_t xBits() {
  return level(PIN_SLCT, NC_LEVEL_SLCT) | (level(PIN_PE, NC_LEVEL_PE) << 1) |
         (level(PIN_BUSY, NC_LEVEL_BUSY) << 2);
}
static inline uint8_t xTbl() { return xBits() | (xAck() << 3); }

// tmo in units of 100 ms; 0 = forever (aborted by the PC sending 0x1B)
static bool xTimedOut(uint32_t t0, uint8_t tmo) {
  if (!Serial.dtr()) {                  // PC closed the port (DTR off): stop waiting
    aborted = true;
    return true;
  }
  if (tmo) return millis() - t0 >= (uint32_t)tmo * 100;
  if (Serial.available() && Serial.peek() == 0x1B) {
    Serial.read();
    aborted = true;
    return true;
  }
  return false;
}

static bool xWaitAck(uint8_t want, uint8_t tmo) {
  uint32_t t0 = millis();
  while (xAck() != want) if (xTimedOut(t0, tmo)) return false;
  return true;
}

static bool xWaitWhile(uint8_t tbl, uint8_t tmo) {
  uint32_t t0 = millis();
  while (xTbl() == tbl) if (xTimedOut(t0, tmo)) return false;
  return true;
}

// Idle state of the lines, as X-Link leaves them: data 00h, SELECT IN low.
static void xIdle() {
  writeControl((ctrlLatch & 0x04) | 0x08);
  writeData(0x00);
}

// X-Link 0x4130b0: send one byte
static void xSend(uint8_t b, uint8_t tmo) {
  if (xerr) return;                     // X-Link stops after a comms error too
  writeData(b);
  writeControl(0x00);
  if (!xWaitAck(1, tmo)) { xerr = 1; xIdle(); return; }
  writeControl(0x08);
  if (!xWaitWhile(0x08, tmo)) { xerr = 1; xIdle(); }
}

// X-Link 0x4157e0 / 0x415240: receive one byte.
// 0 = ok, 1 = timeout/abort, 2 = start marker missing
static uint8_t xRecv(uint8_t *out, bool newer, uint8_t tmo) {
  if (!xWaitAck(1, tmo)) return 1;
  uint8_t s1 = xBits();
  writeControl(0x00);
  if (!(s1 & 4)) return 2;
  if (!xWaitAck(0, tmo)) return 1;
  uint8_t s2 = xBits();
  writeControl(0x08);
  if (!xWaitAck(1, tmo)) return 1;
  uint8_t s3 = xBits();
  writeControl(0x00);
  if (!xWaitAck(0, tmo)) return 1;
  writeControl(0x08);
  if (newer && !xWaitWhile(0x01, tmo)) return 1;  // cartridge version > 2
  *out = (uint8_t)(((s1 & 3) << 6) | ((s2 & 7) << 3) | (s3 & 7));
  return 0;
}

// 'y': n bytes, then 1 status byte (1 = ok, 0 = timeout/abort, 2 = no start
// marker). After a failure the rest is padded with 0.
static void xRecvBlock(uint16_t n, uint8_t flags, uint8_t tmo) {
  uint8_t chunk[64], fill = 0, st = xerr ? 0 : 1;
  aborted = false;
  xerr = 0;
  for (uint16_t i = 0; i < n; i++) {
    uint8_t v = 0;
    if (st == 1) {
      uint8_t r = xRecv(&v, flags & 1, tmo);
      if (r) { st = (r == 2) ? 2 : 0; v = 0; xIdle(); }
    }
    chunk[fill++] = v;
    if (fill == sizeof(chunk)) { Serial.write(chunk, fill); fill = 0; }
  }
  if (fill) Serial.write(chunk, fill);
  Serial.write(st);
}

// 't': X-Link 0x413740 "turbo" receive. The PC writes 01h/02h/04h on the data
// lines, the cartridge answers each with an ACK toggle and 3 bits.
// flags bit0 = start of a transfer: data 00h, wait for status 4, data ECh,
// wait for status != 4. The ACK phase continues across 't' commands.
static uint8_t tAck;

static bool xWaitTbl(uint8_t tbl, uint8_t tmo) {
  uint32_t t0 = millis();
  while (xTbl() != tbl) if (xTimedOut(t0, tmo)) return false;
  return true;
}

static bool tStep(uint8_t out, uint8_t tmo, uint8_t *bits) {
  writeData(out);
  tAck ^= 1;
  if (!xWaitAck(tAck, tmo)) return false;
  *bits = xBits();
  return true;
}

static void xTurboBlock(uint16_t n, uint8_t flags, uint8_t tmo) {
  uint8_t chunk[64], fill = 0, st = xerr ? 0 : 1;
  uint8_t st0 = st;
  aborted = false;
  xerr = 0;
  if (st && (flags & 1)) {
    writeData(0x00);
    if (!xWaitTbl(4, tmo)) st = 0;
    else {
      writeData(0xEC);
      if (!xWaitWhile(4, tmo)) st = 0;
    }
    tAck = 0;
  }
  for (uint16_t i = 0; i < n; i++) {
    uint8_t v = 0, a, b, c;
    if (st == 1) {
      if (tStep(0x01, tmo, &a) && tStep(0x02, tmo, &b) && tStep(0x04, tmo, &c))
        v = (uint8_t)(((a & 3) << 6) | ((b & 7) << 3) | (c & 7));
      else
        st = 0;
    }
    chunk[fill++] = v;
    if (fill == sizeof(chunk)) { Serial.write(chunk, fill); fill = 0; }
  }
  if (fill) Serial.write(chunk, fill);
  Serial.write(st);
  if (st0 && !st) xIdle();              // failed in this block (not already failed before)
}

static int waitByte() {
  uint32_t t = millis();
  while (!Serial.available()) {
    if (millis() - t > 100) return -1;
  }
  return Serial.read();
}

void setup() {
  initPins();
  resetState();
  Serial.begin(115200);        // baud rate does not matter over USB, but NOT 1200 (= bootloader)
}

void loop() {
  while (Serial.available()) {
    int c = Serial.read();
    switch (c) {
      case 'W': {
        int r = waitByte(); if (r < 0) break;
        int v = waitByte(); if (v < 0) break;
        writeRegister((uint8_t)r, (uint8_t)v);
        break;
      }
      case 'R': {
        int r = waitByte(); if (r < 0) break;
        Serial.write(readRegister((uint8_t)r));
        break;
      }
      case 'X': {
        int b = waitByte(); if (b < 0) break;
        int t = waitByte(); if (t < 0) break;
        if (dataIsInput) writeControl(ctrlLatch & ~0x20);   // data must be an output
        exchangeByte((uint8_t)b, (uint8_t)t);
        break;
      }
      case 'B': {
        int lo = waitByte(); if (lo < 0) break;
        int hi = waitByte(); if (hi < 0) break;
        if (dataIsInput) writeControl(ctrlLatch & ~0x20);
        receiveBlock((uint16_t)(lo | (hi << 8)));
        break;
      }
      case 'S': {
        int lo = waitByte(); if (lo < 0) break;
        int hi = waitByte(); if (hi < 0) break;
        uint16_t n = (uint16_t)(lo | (hi << 8));
        if (n > sizeof(sendBuf)) break;   // invalid
        if (dataIsInput) writeControl(ctrlLatch & ~0x20);
        sendBlock(n);
        break;
      }
      case 'x': {
        int b = waitByte(); if (b < 0) break;
        int t = waitByte(); if (t < 0) break;
        if (t == 0) t = 50;              // never wait forever: the stream holds more commands
        xSend((uint8_t)b, (uint8_t)t);
        break;
      }
      case 'y': {
        int lo = waitByte(); if (lo < 0) break;
        int hi = waitByte(); if (hi < 0) break;
        int f  = waitByte(); if (f < 0) break;
        int t  = waitByte(); if (t < 0) break;
        xRecvBlock((uint16_t)(lo | (hi << 8)), (uint8_t)f, (uint8_t)t);
        break;
      }
      case 't': {
        int lo = waitByte(); if (lo < 0) break;
        int hi = waitByte(); if (hi < 0) break;
        int f  = waitByte(); if (f < 0) break;
        int t  = waitByte(); if (t < 0) break;
        xTurboBlock((uint16_t)(lo | (hi << 8)), (uint8_t)f, (uint8_t)t);
        break;
      }
      case 0x1B:
        break;                 // abort outside an 'X': ignore
      case '?':
        Serial.print(F("LPTUSB7\n"));
        break;
      case 'Z':
        xerr = 0;
        resetState();
        break;
      default:
        break;                 // unknown byte: ignore
    }
  }
}
