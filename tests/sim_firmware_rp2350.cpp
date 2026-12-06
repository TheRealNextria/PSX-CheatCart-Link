// Simulation test for firmware-rp2350/LPTUSB_RP2350 on the PC (no hardware).
// Same checks as sim_firmware.cpp (Pro Micro), with an emulated Pico SDK GPIO
// layer instead of the Arduino AVR functions, plus:
//   - Datel timing: the flag on D4 rises only after the nibble pins, with at
//     least DATEL_PIN_US between the last nibble pin and the flag
//   - bidirectional data (control bit 5) and the reset state of the pins
//
// Build and run (Linux/WSL):  g++ -std=c++17 -O1 -o sim2350 sim_firmware_rp2350.cpp && ./sim2350
#include <cstdint>
#include <cstdio>
#include <deque>
#include <vector>
#include <string>

// ---------------- emulated Pico SDK / Arduino-Pico ----------------
#define GPIO_IN false
#define GPIO_OUT true
#define F(x) x

static bool pinDir[32];          // true = output
static int  pinOut[32];          // output latch
static bool pinPull[32];
static uint32_t simMillis, simMicros;
static void cartTick();          // cartridge reacts to the pins
static void logPin(unsigned p, int v);

void gpio_init(unsigned p) { pinDir[p] = false; pinOut[p] = 0; pinPull[p] = false; cartTick(); }
void gpio_pull_up(unsigned p) { pinPull[p] = true; }
void gpio_set_dir(unsigned p, bool out) { pinDir[p] = out; cartTick(); }
void gpio_put(unsigned p, bool v) { if (pinOut[p] != (int)v) logPin(p, v); pinOut[p] = v ? 1 : 0; cartTick(); }
void gpio_put_masked(uint32_t mask, uint32_t v) {
  for (unsigned p = 0; p < 32; p++)
    if ((mask >> p) & 1) { int b = (v >> p) & 1; if (pinOut[p] != b) logPin(p, b); pinOut[p] = b; }
  cartTick();
}
bool gpio_get(unsigned p);
uint32_t millis() { return simMillis; }
void delayMicroseconds(unsigned us) { simMicros += us; }

struct FakeSerial {
  std::deque<uint8_t> in, out;
  bool dtrOn = true;
  void begin(long) {}
  bool dtr() { return dtrOn; }
  int available() { return (int)in.size(); }
  int read() { if (in.empty()) return -1; int c = in.front(); in.pop_front(); return c; }
  int peek() { return in.empty() ? -1 : in.front(); }
  void write(uint8_t b) { out.push_back(b); }
  void write(const uint8_t *b, size_t n) { for (size_t i = 0; i < n; i++) out.push_back(b[i]); }
  void print(const char *s) { while (*s) out.push_back((uint8_t)*s++); }
} Serial;

// ---------------- firmware ----------------
#define LPTUSB_SIM
#include "../firmware-rp2350/LPTUSB_RP2350/LPTUSB_RP2350.ino"

// ---------------- fake Comms Link cartridge (Equalizer menu) ----------------
// Stands in for the PIO state machine plus the cartridge: answers 'i' with 'd',
// 'n' with 'o', anything else with AAh, unless it is silent.
static bool clAlive = true, clPending = false, clPinsPio = false;
static uint8_t clReply;
static int clRestarts = 0;
static bool commsEnter() { commsActive = true; clPinsPio = true; return true; }
static void commsLeave() { if (commsActive) { commsActive = false; clPinsPio = false; } }
static void commsRestart() { clPending = false; clRestarts++; }
static void commsPut(uint8_t b) {
  if (!clAlive) return;
  clReply = b == 'i' ? 'd' : b == 'n' ? 'o' : 0xAA;
  clPending = true;
}
static bool commsGet(uint8_t *b, uint32_t *ns) {
  simMillis++;                          // every poll advances the time
  if (!clPending) return false;
  clPending = false;
  *b = clReply; *ns = 180;
  return true;
}

// pin change log, to check the order and spacing of the data lines
struct PinEvent { uint32_t us; unsigned pin; int v; };
static std::vector<PinEvent> pinLog;
static void logPin(unsigned p, int v) { pinLog.push_back({simMicros, p, v}); }
// ---------------- fake cartridge ----------------
// Cartridge side of the protocol: when D4 goes high, read the nibble from D0..D3,
// put the reply nibble on SLCT/PE/ACK/BUSY and raise ERROR.
// When D4 goes low, lower ERROR.
static bool cartAlive = true;
static int  cartErr = 0, cartNib = 0, cartLastFlag = 0;
static std::vector<uint8_t> cartRx;     // received nibbles
static uint8_t replyFor(uint8_t n) { return (uint8_t)((n * 7 + 3) & 0x0F); }

// ---------------- fake Xplorer ----------------
// Mode 1 = PC sends: on SELIN high (ctrl 0) latch D0..D7 and raise ACK;
//          on SELIN low drop ACK (tbl 4 = idle).
// Mode 2 = PC receives xpBytes: 3 bits per step, ACK as strobe, SELIN as PC ack.
static int xpMode = 0, xpAck = 0, xpBits = 4, xpLastSel = 0, xpStep = 0;
static bool xpNewer = false;
static size_t xpPos = 0;
static std::vector<uint8_t> xpRx, xpBytes;

static int selinHigh() { return !pinDir[PIN_SELIN] || pinOut[PIN_SELIN]; }

static void xpPresent() {   // put step xpStep of byte xpPos on the lines
  uint8_t v = xpPos < xpBytes.size() ? xpBytes[xpPos] : 0;
  switch (xpStep) {
    case 0: xpBits = 4 | (v >> 6); xpAck = 1; break;
    case 1: xpBits = (v >> 3) & 7; xpAck = 0; break;
    case 2: xpBits = v & 7;        xpAck = 1; break;
    case 3: xpBits = xpNewer ? 1 : 0; xpAck = 0; break;  // tbl 1: PC must wait
  }
}

// Mode 4 = turbo read: data 00h -> status 4, ECh -> status 0, then each new
// data value 01h/02h/04h toggles ACK and shows the next 3 bits of xpBytes.
static int xpLastData = -1;

static void xpTurboTick() {
  int d = 0;
  for (int i = 0; i < 8; i++) if (pinOut[PIN_DATA[i]]) d |= 1 << i;
  // like the cartridge, only react to the value expected next (the pins
  // are set one by one, so intermediate values appear)
  int want = xpLastData == -1 ? 0x00 : xpLastData == 0x00 ? 0xEC :
             xpLastData == 0xEC || xpLastData == 0x04 ? 0x01 :
             xpLastData == 0x01 ? 0x02 : 0x04;
  if (d != want) return;
  xpLastData = d;
  if (d == 0x00) { xpAck = 0; xpBits = 4; return; }
  if (d == 0xEC) { xpAck = 0; xpBits = 0; xpPos = 0; return; }
  uint8_t v = xpPos < xpBytes.size() ? xpBytes[xpPos] : 0;
  xpAck ^= 1;
  if (d == 0x01) xpBits = v >> 6;
  if (d == 0x02) xpBits = (v >> 3) & 7;
  if (d == 0x04) { xpBits = v & 7; xpPos++; }
}

static void xpTick() {
  if (xpMode == 4) { xpTurboTick(); return; }
  int sel = selinHigh();
  if (sel == xpLastSel) return;
  xpLastSel = sel;
  if (xpMode == 1) {
    if (sel) {
      int d = 0;
      for (int i = 0; i < 8; i++) if (pinOut[PIN_DATA[i]]) d |= 1 << i;
      xpRx.push_back((uint8_t)d); xpAck = 1; xpBits = 0;
    } else { xpAck = 0; xpBits = 4; }
  } else if (xpMode == 2) {
    // PC: high after step 0, low after 1, high after 2, low after 3
    if (xpStep == 3) { xpPos++; xpStep = 0; } else xpStep++;
    xpPresent();
  }
}

static void cartTick() {
  if (xpMode) { xpTick(); return; }
  int d = 0;
  for (int i = 0; i < 5; i++) if (PIN_DATA[i] != NC && pinOut[PIN_DATA[i]]) d |= 1 << i;
  int flag = (d >> 4) & 1;
  if (!cartAlive) return;
  if (flag && !cartLastFlag) { cartRx.push_back(d & 0x0F); cartNib = replyFor(d & 0x0F); cartErr = 1; }
  if (!flag && cartLastFlag) { cartErr = 0; }
  cartLastFlag = flag;
}

bool gpio_get(unsigned p) {
  simMillis++;                          // every read advances the time
  if (pinDir[p]) return pinOut[p];
  if (xpMode) {
    if (p == PIN_SLCT) return (xpBits >> 0) & 1;
    if (p == PIN_PE)   return (xpBits >> 1) & 1;
    if (p == PIN_BUSY) return (xpBits >> 2) & 1;
    if (p == PIN_ACK)  return xpAck;
    return 1;
  }
  if (p == PIN_ERROR) return cartAlive ? cartErr : 0;
  if (p == PIN_SLCT)  return (cartNib >> 0) & 1;
  if (p == PIN_PE)    return (cartNib >> 1) & 1;
  if (p == PIN_ACK)   return (cartNib >> 2) & 1;
  if (p == PIN_BUSY)  return (cartNib >> 3) & 1;
  return 1;                             // pull-up
}

// ---------------- helpers ----------------
static int fails = 0;
#define CHECK(c, ...) do { if (!(c)) { fails++; printf("FAIL: " __VA_ARGS__); printf("\n"); } } while (0)

static void send(std::initializer_list<int> b) { for (int x : b) Serial.in.push_back((uint8_t)x); loop(); }
static int get() { if (Serial.out.empty()) return -1; int c = Serial.out.front(); Serial.out.pop_front(); return c; }

static uint8_t expectByte(uint8_t b) { return (uint8_t)((replyFor(b >> 4) << 4) | replyFor(b & 0x0F)); }

// GSPro's nibble routine 0x40abfb, replayed through the registers
static uint8_t gsproNibble(uint8_t n) {
  send({'W', 0, (n & 0x0F) | 0x10});
  for (int i = 0; i < 1000; i++) { send({'R', 1}); if (get() & 0x08) break; }
  send({'R', 1});
  int s = get();
  uint8_t v = (uint8_t)(((s & 0xF0) ^ 0x80) >> 4);
  send({'W', 0, 0});
  for (int i = 0; i < 1000; i++) { send({'R', 1}); if (!(get() & 0x08)) break; }
  return v;
}

int main() {
  setup();

  send({'?'});
  std::string id; for (int c; (c = get()) >= 0;) id += (char)c;
  CHECK(id == "LPTUSB8\n", "ID is '%s'", id.c_str());

  // 1. fast mode, all 256 byte values
  for (int b = 0; b < 256; b++) {
    cartRx.clear();
    send({'X', b, 0});
    int r = get(), ok = get();
    CHECK(r == expectByte((uint8_t)b) && ok == 1, "X %02X -> %02X ok=%d (expected %02X)", b, r, ok, expectByte((uint8_t)b));
    CHECK(cartRx.size() == 2 && cartRx[0] == (b >> 4) && cartRx[1] == (b & 0x0F),
          "cartridge received wrong nibbles for %02X", b);
  }
  printf("fast mode: 256 bytes tested\n");

  // 2. register mode, the way GSPro does it
  for (int n = 0; n < 16; n++) {
    uint8_t v = gsproNibble((uint8_t)n);
    CHECK(v == replyFor((uint8_t)n), "register mode nibble %X -> %X (expected %X)", n, v, replyFor((uint8_t)n));
  }
  printf("register mode: 16 nibbles tested\n");

  // 3. block receive ('B'): 1000 bytes, always sending a 0
  {
    cartRx.clear();
    send({'B', 1000 & 0xFF, 1000 >> 8});
    bool good = Serial.out.size() == 1001;
    for (int i = 0; good && i < 1000; i++) good = (get() == expectByte(0));
    int st = get();
    CHECK(good && st == 1, "block: wrong data or status %d", st);
    CHECK(cartRx.size() == 2000, "block: cartridge got %zu nibbles instead of 2000", cartRx.size());
    bool zeros = true; for (auto n : cartRx) zeros = zeros && n == 0;
    CHECK(zeros, "block: PC did not send only zeros");
    printf("block receive: 1000 bytes tested\n");
  }

  // 3b. block send ('S'): 256 bytes including 0x1B, no reply
  {
    cartRx.clear();
    std::vector<uint8_t> data;
    for (int i = 0; i < 256; i++) data.push_back((uint8_t)(i * 37 + 0x1B));
    data[10] = 0x1B; data[200] = 0x1B;
    Serial.in.push_back('S'); Serial.in.push_back(0); Serial.in.push_back(1);
    for (auto b : data) Serial.in.push_back(b);
    loop();
    CHECK(Serial.out.empty(), "send: unexpected reply (%zu bytes)", Serial.out.size());
    bool same = cartRx.size() == 512;
    for (int i = 0; same && i < 256; i++)
      same = cartRx[2 * i] == (data[i] >> 4) && cartRx[2 * i + 1] == (data[i] & 0x0F);
    CHECK(same, "send: cartridge received different data (%zu nibbles)", cartRx.size());
    send({'X', 0x47, 0});
    int r = get(), ok = get();
    CHECK(r == expectByte(0x47) && ok == 1, "'X' no longer works after a block send");
    printf("block send: 256 bytes tested (with 0x1B in the data)\n");
  }

  // 4. timeout when the cartridge does not reply
  cartAlive = false;
  send({'X', 0x47, 5});
  int r = get(), ok = get();
  CHECK(ok == 0, "expected timeout, got ok=%d", ok);
  (void)r;  // like GSPro 0x40aca1: after a timeout the status lines are read anyway
  printf("timeout: tested\n");

  // 5. wait forever, aborted with 0x1B
  Serial.in.push_back('X'); Serial.in.push_back(0x47); Serial.in.push_back(0); Serial.in.push_back(0x1B);
  loop();
  r = get(); ok = get();
  CHECK(ok == 0 && Serial.out.empty(), "abort with 0x1B does not work (ok=%d)", ok);
  printf("abort: tested\n");

  // 6. aborting a block: exactly n bytes + status 0
  Serial.in.push_back('B'); Serial.in.push_back(50); Serial.in.push_back(0); Serial.in.push_back(0x1B);
  loop();
  CHECK(Serial.out.size() == 51, "block abort: %zu bytes instead of 51", Serial.out.size());
  while (Serial.out.size() > 1) get();
  CHECK(get() == 0, "block abort: status not 0");
  printf("block abort: tested\n");

  // 7. Xplorer: send 256 bytes with 'x'
  send({'Z'});
  cartAlive = true;
  xpMode = 1; xpLastSel = selinHigh(); xpAck = 0; xpBits = 4;
  send({'W', 2, 0x08});
  for (int b = 0; b < 256; b++) {
    Serial.in.push_back('x'); Serial.in.push_back((uint8_t)b); Serial.in.push_back(10);
  }
  loop();
  CHECK(xpRx.size() == 256, "Xplorer send: %zu bytes arrived", xpRx.size());
  for (size_t i = 0; i < xpRx.size(); i++) CHECK(xpRx[i] == i, "Xplorer send: byte %zu = %02X", i, xpRx[i]);
  printf("xplorer send: 256 bytes tested\n");

  // 8. Xplorer: receive 256 bytes with 'y', old and newer cartridge
  for (int newer = 0; newer < 2; newer++) {
    xpBytes.clear();
    for (int b = 0; b < 256; b++) xpBytes.push_back((uint8_t)(b ^ 0x5A));
    xpMode = 2; xpNewer = newer; xpPos = 0; xpStep = 0;
    send({'W', 2, 0x08});
    xpLastSel = selinHigh(); xpPresent();
    send({'y', 0, 1, newer, 10});
    CHECK(Serial.out.size() == 257, "Xplorer receive: %zu bytes instead of 257", Serial.out.size());
    for (int b = 0; b < 256 && !Serial.out.empty(); b++) {
      int v = get();
      CHECK(v == (b ^ 0x5A), "Xplorer receive (newer=%d): byte %d = %02X", newer, b, v);
    }
    CHECK(get() == 1, "Xplorer receive: status not ok");
  }
  printf("xplorer receive: 2 x 256 bytes tested\n");

  // 9. Xplorer: start marker missing -> status 2; silent cartridge -> 'x'
  //    timeout reported by the next 'y'
  xpBytes.assign(4, 0); xpPos = 0; xpStep = 0; xpPresent(); xpBits = 0;
  send({'y', 4, 0, 0, 5});
  CHECK(Serial.out.size() == 5, "Xplorer no-marker: %zu bytes", Serial.out.size());
  while (Serial.out.size() > 1) get();
  CHECK(get() == 2, "Xplorer no-marker: status not 2");
  xpMode = 1; xpAck = 0; xpBits = 4;
  send({'W', 2, 0x08});
  xpMode = 3;                                  // cartridge silent
  send({'x', 0x11, 2});
  send({'y', 1, 0, 0, 2});
  get();
  CHECK(get() == 0, "Xplorer: send timeout not reported by the next 'y'");
  // after the timeout the lines must be back in the idle state (data 00h, SELECT IN low),
  // not left on "byte ready" with the byte on the data lines
  CHECK(dataLatch == 0 && (ctrlLatch & 0x08) && !selinHigh(),
        "Xplorer: lines not idle after a send timeout (data %02X, control %02X)", dataLatch, ctrlLatch);
  // PC closes the port (DTR off) during an endless wait: the firmware stops waiting
  xpMode = 3;
  Serial.dtrOn = false;
  send({'y', 1, 0, 0, 0});
  Serial.dtrOn = true;
  CHECK(Serial.out.size() == 2, "Xplorer: wait not stopped by DTR off (%zu bytes)", Serial.out.size());
  get();
  CHECK(get() == 0, "Xplorer: DTR off did not give status 0");
  CHECK(dataLatch == 0 && !selinHigh(), "Xplorer: lines not idle after DTR off");
  printf("xplorer errors: tested\n");

  // 10. Xplorer turbo read ('t'), split over two commands (ACK phase continues)
  send({'Z'});
  xpBytes.clear();
  for (int b = 0; b < 300; b++) xpBytes.push_back((uint8_t)(b * 37 + 11));
  xpMode = 4; xpLastData = -1; xpAck = 0; xpBits = 0;
  send({'t', 101, 0, 1, 10});
  send({'t', 199, 0, 0, 10});
  CHECK(Serial.out.size() == 302, "Xplorer turbo: %zu bytes instead of 302", Serial.out.size());
  for (int b = 0; b < 300 && !Serial.out.empty(); b++) {
    if (b == 101) CHECK(get() == 1, "Xplorer turbo: first status not ok");
    int v = get();
    CHECK(v == (uint8_t)(b * 37 + 11), "Xplorer turbo: byte %d = %02X", b, v);
  }
  CHECK(get() == 1, "Xplorer turbo: status not ok");
  // turbo read with a silent cartridge: status 0 and the lines back to idle
  xpMode = 3;
  send({'t', 10, 0, 0, 2});
  CHECK(Serial.out.size() == 11, "Xplorer turbo timeout: %zu bytes", Serial.out.size());
  while (Serial.out.size() > 1) get();
  CHECK(get() == 0, "Xplorer turbo timeout: status not 0");
  CHECK(dataLatch == 0 && !selinHigh(), "Xplorer turbo timeout: lines not idle (data %02X)", dataLatch);
  printf("xplorer turbo: 300 bytes tested\n");

  // power-up / 'Z' state: SELECT IN low (Xplorer idle), data 00h
  send({'Z'});
  CHECK(dataLatch == 0 && ctrlLatch == 0x0C && !selinHigh(), "reset state: data %02X, control %02X", dataLatch, ctrlLatch);
  {
    bool outs = true;
    for (int i = 0; i < 8; i++) outs = outs && pinDir[PIN_DATA[i]] && pinOut[PIN_DATA[i]] == 0;
    const int8_t st[] = { PIN_ACK, PIN_BUSY, PIN_PE, PIN_SLCT, PIN_ERROR };
    for (int8_t p : st) outs = outs && !pinDir[p] && pinPull[p];
    CHECK(outs, "reset state: data pins not driven low, or status pins not inputs with pull-up");
  }

  // 11. Datel timing: in 'X' every D4 rise comes after the nibble pins, at
  //     least DATEL_PIN_US later; the pins change one at a time
  xpMode = 0; cartAlive = true; cartLastFlag = 0; cartErr = 0;
  {
    int bad = 0, rises = 0;
    for (int b = 0; b < 256; b++) {
      pinLog.clear();
      send({'X', b, 0});
      get(); get();
      uint32_t lastNib = 0; bool haveNib = false;
      for (size_t i = 0; i < pinLog.size(); i++) {
        const PinEvent &e = pinLog[i];
        int bit = -1;
        for (int k = 0; k < 8; k++) if (e.pin == (unsigned)PIN_DATA[k]) bit = k;
        if (i && pinLog[i - 1].us == e.us) bad++;                 // two pins at once
        if (bit == 4 && e.v == 1) {
          rises++;
          if (haveNib && e.us - lastNib < DATEL_PIN_US) bad++;
        } else if (bit >= 0 && bit < 4) { lastNib = e.us; haveNib = true; }
        else if (bit != 4) bad++;                                 // D5..D7 (or other pins) must not change
      }
    }
    CHECK(bad == 0 && rises == 512, "Datel timing: %d bad pin changes, %d flag rises", bad, rises);
    printf("datel timing: tested\n");
  }

  // 12. bidirectional data: control bit 5 makes the data pins inputs
  send({'W', 0, 0xA5});
  send({'W', 2, 0x2C});
  bool allIn = true;
  for (int i = 0; i < 8; i++) allIn = allIn && !pinDir[PIN_DATA[i]];
  send({'R', 0});
  int rd = get();
  CHECK(allIn && rd == 0xFF, "bidir: pins input=%d, read %02X (expected FF from the pull-ups)", allIn, rd);
  send({'W', 2, 0x0C});
  int d = 0;
  for (int i = 0; i < 8; i++) if (pinDir[PIN_DATA[i]] && pinOut[PIN_DATA[i]]) d |= 1 << i;
  CHECK(d == 0xA5, "bidir: back to output shows %02X instead of A5", d);
  send({'Z'});
  printf("bidirectional data: tested\n");

  // 13. Comms Link ('C'): Equalizer handshake, timeout, abort, back to normal pins
  {
    send({'C', 'i', 100});
    int r1 = get(), s1 = get(), l1 = get() | (get() << 8);
    send({'C', 'n', 100});
    int r2 = get(), s2 = get(); get(); get();
    CHECK(r1 == 'd' && s1 == 1 && l1 == 180 && r2 == 'o' && s2 == 1,
          "comms: handshake %02X/%d (%d ns), %02X/%d", r1, s1, l1, r2, s2);
    CHECK(commsActive, "comms: not in Comms Link mode after 'C'");
    send({'?'});
    while (!Serial.out.empty()) get();
    CHECK(commsActive, "comms: '?' left Comms Link mode");
    clAlive = false;
    int before = clRestarts;
    send({'C', 'i', 5});
    int r3 = get(), s3 = get(); get(); get();
    CHECK(r3 == 0 && s3 == 0 && clRestarts == before + 1, "comms: timeout gave %02X/%d", r3, s3);
    Serial.in.push_back('C'); Serial.in.push_back('i'); Serial.in.push_back(0); Serial.in.push_back(0x1B);
    loop();
    CHECK(Serial.out.size() == 4 && Serial.out[1] == 0, "comms: abort with 0x1B (%zu bytes)", Serial.out.size());
    while (!Serial.out.empty()) get();
    clAlive = true;
    send({'X', 0x47, 0});
    int r4 = get(), ok4 = get();
    CHECK(!commsActive && !clPinsPio && r4 == expectByte(0x47) && ok4 == 1,
          "comms: 'X' after 'C' (active %d, %02X ok=%d)", commsActive, r4, ok4);
    send({'C', 'i', 100}); get(); get(); get(); get();
    send({'Z'});
    CHECK(!commsActive, "comms: 'Z' did not leave Comms Link mode");
    printf("comms link: tested\n");
  }

  printf(fails ? "\n%d FAILURES\n" : "\nALL OK\n", fails);
  return fails ? 1 : 0;
}
