/*
  LPTUSB - USB to parallel port (LPT) bridge for PS1 cheat cartridges
  Board: Pro Micro / Arduino Leonardo / Arduino Micro (ATmega32u4, 5 V)
  In the Arduino IDE: Tools > Board > "Arduino Leonardo"

  The PC (LPTUSB.dll) sends commands over the virtual COM port:
    'W' reg val   write register (0 = data, 2 = control)       -> no reply
    'R' reg       read register (0 = data, 1 = status, 2 = control) -> 1 byte
    '?'           identification                               -> "LPTUSB7
"
    'Z'           reset everything to the initial state
    'X' byte tmo  (fast) exchange 1 byte with the cartridge using the
                  Datel V3 nibble protocol. tmo = timeout per step in ms,
                  0 = forever (can be aborted with byte 0x1B)  -> 2 bytes: reply, ok(1)/timeout(0)
    'B' lo hi     (block) send a 0 n = lo + 256*hi times and collect the
                  replies, wait forever (can be aborted with 0x1B)
                                                               -> n data bytes + 1 status byte (1 = ok)
    'S' lo hi d.. (block send) exchange n = lo + 256*hi (max 256) data
                  bytes, ignore the replies                    -> no reply
    'x' byte tmo  (Xplorer / X-Link 95) send 1 byte with the Xplorer handshake.
                  tmo in 100 ms units (0 = 5 s). A timeout is remembered and
                  reported by the next 'y'                     -> no reply
    'y' lo hi flags tmo  (Xplorer) receive n = lo + 256*hi bytes. flags bit0 =
                  cartridge version > 2. tmo in 100 ms units, 0 = forever
                  (can be aborted with 0x1B)                   -> n data bytes + 1 status byte
                  (1 = ok, 0 = timeout/abort, 2 = start marker missing)
    't' lo hi flags tmo  (Xplorer) "turbo" receive of n bytes (PC writes
                  01h/02h/04h, cartridge toggles ACK). flags bit0 = start of
                  a transfer (00h/ECh preamble)                -> n data bytes + 1 status byte
  The registers behave like a standard PC parallel port (SPP, with
  bidirectional mode via control bit 5).

  Datel V3 protocol (extracted from GSPro, see PROTOCOL.md):
    PC -> cartridge : D0..D3 = nibble, D4 = "valid" flag
    cartridge -> PC : pin 15 (ERROR) = "valid" flag,
                      nibble on pin 13 (bit0), 12 (bit1), 10 (bit2), 11 (bit3)

  ============================================================
  PIN TABLE: adjust this to your wiring.
  Number = Arduino pin number as printed on the Pro Micro
  (A0 = 18, A1 = 19, A2 = 20, A3 = 21). NC = not connected.
  ============================================================
*/

#define NC -1

// Data lines D0..D7  (DB25 pin 2..9)
// GSPro only uses D0..D4 (pin 2..6). X-Link 95 (Xplorer) needs all eight.
const int8_t PIN_DATA[8] = { 2, 3, 4, 5, 6, 7, 8, 9 };

// Status lines (inputs, read by the PC). All five are needed for the V3 cartridge.
// On the Pro Micro, 10, 16, 14, 15 and A0 are next to each other on the same side.
const int8_t PIN_ACK   = 10;  // DB25 pin 10  nibble bit 2
const int8_t PIN_BUSY  = 16;  // DB25 pin 11  nibble bit 3
const int8_t PIN_PE    = 14;  // DB25 pin 12  nibble bit 1
const int8_t PIN_SLCT  = 15;  // DB25 pin 13  nibble bit 0
const int8_t PIN_ERROR = 18;  // DB25 pin 15  "valid" flag (A0)

// Control lines (outputs from the PC). GSPro does not use them.
// X-Link 95 uses SELECT IN (pin 17) as the PC's acknowledge when receiving.
// Driven "open collector": low = pull to GND, high = release.
const int8_t PIN_STROBE = NC; // DB25 pin 1
const int8_t PIN_AUTOFD = NC; // DB25 pin 14
const int8_t PIN_INIT   = NC; // DB25 pin 16
const int8_t PIN_SELIN  = 19; // DB25 pin 17 (A1)

// Level reported for status lines that are NC (open pin with pull-up = 1)
const uint8_t NC_LEVEL_ACK   = 1;
const uint8_t NC_LEVEL_BUSY  = 1;
const uint8_t NC_LEVEL_PE    = 1;
const uint8_t NC_LEVEL_SLCT  = 1;
const uint8_t NC_LEVEL_ERROR = 1;


// ============================================================

static uint8_t dataLatch = 0x00;
static uint8_t ctrlLatch = 0x0C;    // INIT high (inactive), SELECT IN low (Xplorer idle)
static bool    dataIsInput = false;

#ifndef LPTUSB_SIM
// Fast pin access through the AVR port registers (digitalRead/digitalWrite
// take a few microseconds each). Also makes a data write change all lines of
// one port at the same moment, with interrupts off across the ports.
struct FastPin { volatile uint8_t *reg; uint8_t mask; };
static FastPin fastIn[32];
static volatile uint8_t *dataPortReg[8];
static uint8_t dataPortMask[8], dataPortBits[8][8], nDataPorts;

static void initFastPins() {
  for (int8_t p = 0; p < NUM_DIGITAL_PINS && p < 32; p++) {
    uint8_t port = digitalPinToPort(p);
    fastIn[p].reg = port == NOT_A_PIN ? 0 : portInputRegister(port);
    fastIn[p].mask = port == NOT_A_PIN ? 0 : digitalPinToBitMask(p);
  }
  nDataPorts = 0;
  for (uint8_t i = 0; i < 8; i++) {
    if (PIN_DATA[i] == NC) continue;
    volatile uint8_t *r = portOutputRegister(digitalPinToPort(PIN_DATA[i]));
    uint8_t k = 0;
    while (k < nDataPorts && dataPortReg[k] != r) k++;
    if (k == nDataPorts) { dataPortReg[k] = r; dataPortMask[k] = 0; nDataPorts++; }
    dataPortMask[k] |= digitalPinToBitMask(PIN_DATA[i]);
    dataPortBits[k][i] = digitalPinToBitMask(PIN_DATA[i]);
  }
}

static inline uint8_t level(int8_t pin, uint8_t ncLevel) {
  if (pin == NC) return ncLevel;
  return (*fastIn[pin].reg & fastIn[pin].mask) ? 1 : 0;
}
#else
static void initFastPins() {}
static inline uint8_t level(int8_t pin, uint8_t ncLevel) {
  return pin == NC ? ncLevel : (digitalRead(pin) ? 1 : 0);
}
#endif

// open-collector output: high = release (pull-up), low = pull to GND
static void setOC(int8_t pin, bool high) {
  if (pin == NC) return;
  if (high) {
    pinMode(pin, INPUT_PULLUP);
  } else {
    digitalWrite(pin, LOW);
    pinMode(pin, OUTPUT);
  }
}

static void writeDataPins() {
#ifndef LPTUSB_SIM
  uint8_t v[8];
  for (uint8_t k = 0; k < nDataPorts; k++) {
    v[k] = 0;
    for (uint8_t i = 0; i < 8; i++)
      if ((dataLatch >> i) & 1) v[k] |= dataPortBits[k][i];
  }
  uint8_t s = SREG;
  cli();
  for (uint8_t k = 0; k < nDataPorts; k++)
    *dataPortReg[k] = (*dataPortReg[k] & ~dataPortMask[k]) | v[k];
  SREG = s;
#else
  for (uint8_t i = 0; i < 8; i++) {
    if (PIN_DATA[i] == NC) continue;
    digitalWrite(PIN_DATA[i], (dataLatch >> i) & 1);
  }
#endif
}

static void applyDataDirection() {
  bool wantInput = (ctrlLatch & 0x20) != 0;
  if (wantInput == dataIsInput) return;
  dataIsInput = wantInput;
  for (uint8_t i = 0; i < 8; i++) {
    int8_t p = PIN_DATA[i];
    if (p == NC) continue;
    if (wantInput) {
      pinMode(p, INPUT_PULLUP);
    } else {
      digitalWrite(p, (dataLatch >> i) & 1);
      pinMode(p, OUTPUT);
    }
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
    if (inputs[i] != NC) pinMode(inputs[i], INPUT_PULLUP);

  dataLatch = 0x00;
  dataIsInput = true;          // force applyDataDirection to set the pins
  // 0Ch like a PC parallel port after boot. SELECT IN must be low: high is the
  // Xplorer's "byte ready", and a cartridge that sees it waits for a byte that
  // never comes (phantom byte, or a black screen after a console reset).
  ctrlLatch = 0x0C;
  writeControl(ctrlLatch);     // set control lines, data as output
  writeDataPins();
}

// ---- fast path: Datel V3 nibble exchange, same steps as GSPro ----
// tmo = timeout per wait step in ms. 0 = wait forever (like GSPro 0x40abfb),
// can be aborted by the PC sending byte 0x1B.
static bool aborted;

// The Datel V3 exchange keeps the pin timing of LPTUSB4: digitalRead and
// digitalWrite, one pin after the other (D0..D7, so the flag on D4 comes after
// the nibble). The fast port-register access added for the Xplorer made the
// GameShark's code list download stall; LPTUSB4 with this timing works.
static inline uint8_t levelSlow(int8_t pin, uint8_t ncLevel) {
  return pin == NC ? ncLevel : (digitalRead(pin) ? 1 : 0);
}

// Only the pins whose level changes are written, still one after the other in
// the order D0..D7, so the flag on D4 still comes after the nibble. The pins
// always hold dataLatch while data is an output, so the other pins already
// have the right level. A received byte (PC sends nibble 0) then costs one
// pin write per step (D4 on, D4 off) instead of eight.
static void writeDataSlow(uint8_t v) {
  uint8_t diff = dataLatch ^ v;
  dataLatch = v;
  if (dataIsInput) return;
  for (uint8_t i = 0; i < 8; i++)
    if (((diff >> i) & 1) && PIN_DATA[i] != NC) digitalWrite(PIN_DATA[i], (v >> i) & 1);
}

static bool waitError(uint8_t want, uint8_t tmo) {
  uint32_t t = millis();
  uint8_t poll = 0;
  while (levelSlow(PIN_ERROR, NC_LEVEL_ERROR) != want) {
    if (tmo) {
      if (millis() - t >= tmo) return false;
    } else if (++poll == 0 && Serial.available() && Serial.peek() == 0x1B) {
      // the USB check is slow; doing it only every 256 polls lets the loop
      // see ERROR change sooner (an abort still lands within a millisecond)
      Serial.read();
      aborted = true;
      return false;
    }
  }
  return true;
}

static uint8_t nibbleIn() {
  return (levelSlow(PIN_SLCT, 1) << 0) | (levelSlow(PIN_PE, 1) << 1) |
         (levelSlow(PIN_ACK, 1) << 2)  | (levelSlow(PIN_BUSY, 1) << 3);
}

// Behaves like GSPro 0x40aca1: on a timeout in the first wait step, continue anyway;
// on a timeout in the second wait step, the nibble is 0.
static uint8_t exchangeNibble(uint8_t out, uint8_t tmo, bool *ok) {
  writeDataSlow((out & 0x0F) | 0x10);   // nibble + flag
  if (!waitError(1, tmo)) *ok = false;
  if (aborted) { writeDataSlow(0); return 0; }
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

// Block receive: send a 0 n times and keep the replies (as GSPro's receive
// loops do). Returns exactly n data bytes (padded with 0 after an abort),
// followed by 1 status byte: 1 = ok, 0 = aborted.
static void receiveBlock(uint16_t n) {
  uint8_t chunk[32];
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

// Block send: exchange n bytes and ignore the replies (as GSPro's send loop
// 0x40a176 does). The whole payload is read first, so a 0x1B in the data is
// not taken as "abort". No reply to the PC.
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
// Used after every failed or aborted transfer, so a hung console does not keep
// seeing "byte ready" (or a turbo step) until the adapter is unplugged.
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
  uint8_t chunk[32], fill = 0, st = xerr ? 0 : 1;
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
  uint8_t chunk[32], fill = 0, st = xerr ? 0 : 1;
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
  initFastPins();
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
