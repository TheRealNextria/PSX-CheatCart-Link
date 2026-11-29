/*
  LPTUSB - USB to parallel port (LPT) bridge for PS1 cheat cartridges
  Board: Pro Micro / Arduino Leonardo / Arduino Micro (ATmega32u4, 5 V)
  In the Arduino IDE: Tools > Board > "Arduino Leonardo"

  The PC (LPTUSB.dll) sends commands over the virtual COM port:
    'W' reg val   write register (0 = data, 2 = control)       -> no reply
    'R' reg       read register (0 = data, 1 = status, 2 = control) -> 1 byte
    '?'           identification                               -> "LPTUSB4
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
// GSPro only uses D0..D4 (pin 2..6). D5..D7 can stay NC.
const int8_t PIN_DATA[8] = { 2, 3, 4, 5, 6, NC, NC, NC };

// Status lines (inputs, read by the PC). All five are needed for the V3 cartridge.
// On the Pro Micro, 10, 16, 14, 15 and A0 are next to each other on the same side.
const int8_t PIN_ACK   = 10;  // DB25 pin 10  nibble bit 2
const int8_t PIN_BUSY  = 16;  // DB25 pin 11  nibble bit 3
const int8_t PIN_PE    = 14;  // DB25 pin 12  nibble bit 1
const int8_t PIN_SLCT  = 15;  // DB25 pin 13  nibble bit 0
const int8_t PIN_ERROR = 18;  // DB25 pin 15  "valid" flag (A0)

// Control lines (outputs from the PC). GSPro does not use them; leave them NC.
// Driven "open collector": low = pull to GND, high = release.
const int8_t PIN_STROBE = NC; // DB25 pin 1
const int8_t PIN_AUTOFD = NC; // DB25 pin 14
const int8_t PIN_INIT   = NC; // DB25 pin 16
const int8_t PIN_SELIN  = NC; // DB25 pin 17

// Level reported for status lines that are NC (open pin with pull-up = 1)
const uint8_t NC_LEVEL_ACK   = 1;
const uint8_t NC_LEVEL_BUSY  = 1;
const uint8_t NC_LEVEL_PE    = 1;
const uint8_t NC_LEVEL_SLCT  = 1;
const uint8_t NC_LEVEL_ERROR = 1;


// ============================================================

static uint8_t dataLatch = 0x00;
static uint8_t ctrlLatch = 0x04;    // INIT high (inactive), rest inactive
static bool    dataIsInput = false;

static inline uint8_t level(int8_t pin, uint8_t ncLevel) {
  return pin == NC ? ncLevel : (digitalRead(pin) ? 1 : 0);
}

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
  for (uint8_t i = 0; i < 8; i++) {
    if (PIN_DATA[i] == NC) continue;
    digitalWrite(PIN_DATA[i], (dataLatch >> i) & 1);
  }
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
  ctrlLatch = 0x04;
  writeControl(ctrlLatch);     // set control lines, data as output
  writeDataPins();
}

// ---- fast path: Datel V3 nibble exchange, same steps as GSPro ----
// tmo = timeout per wait step in ms. 0 = wait forever (like GSPro 0x40abfb),
// can be aborted by the PC sending byte 0x1B.
static bool aborted;

static bool waitError(uint8_t want, uint8_t tmo) {
  uint32_t t = millis();
  while (level(PIN_ERROR, NC_LEVEL_ERROR) != want) {
    if (tmo) {
      if (millis() - t >= tmo) return false;
    } else if (Serial.available() && Serial.peek() == 0x1B) {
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
  writeData((out & 0x0F) | 0x10);       // nibble + flag
  if (!waitError(1, tmo)) *ok = false;
  if (aborted) { writeData(0); return 0; }
  uint8_t v = nibbleIn();
  writeData(0);                         // clear flag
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

static int waitByte() {
  uint32_t t = millis();
  while (!Serial.available()) {
    if (millis() - t > 100) return -1;
  }
  return Serial.read();
}

void setup() {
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
      case 0x1B:
        break;                 // abort outside an 'X': ignore
      case '?':
        Serial.print(F("LPTUSB4\n"));
        break;
      case 'Z':
        resetState();
        break;
      default:
        break;                 // unknown byte: ignore
    }
  }
}
