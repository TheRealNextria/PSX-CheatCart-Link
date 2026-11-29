// Simulation test for LPTUSB.ino on the PC (no hardware needed).
// Emulates the Arduino functions and a Datel V3 cartridge on the other side
// of the DB25. Checks:
//   1. fast mode ('X'): reply bytes are correct
//   2. register mode ('W'/'R'): GSPro's decoding of the status register
//      ((s & 0xF0) ^ 0x80) >> 4 yields the same nibble
//   3. block receive ('B') and block send ('S')
//   4. timeout behaviour when the cartridge does not respond, and aborting
//
// Build and run (Linux/WSL):  g++ -std=c++17 -O1 -o sim sim_firmware.cpp && ./sim
#include <cstdint>
#include <cstdio>
#include <deque>
#include <vector>
#include <string>

// ---------------- emulated Arduino ----------------
#define INPUT 0
#define OUTPUT 1
#define INPUT_PULLUP 2
#define LOW 0
#define HIGH 1
#define F(x) x
typedef uint8_t byte;

static int pinModeTab[32];
static int pinOut[32];          // what the Pro Micro drives
static uint32_t simMillis;
static void cartTick();          // cartridge reacts to the pins

void pinMode(int p, int m) { pinModeTab[p] = m; }
void digitalWrite(int p, int v) { pinOut[p] = v ? 1 : 0; cartTick(); }
int digitalRead(int p);
uint32_t millis() { return simMillis; }

struct FakeSerial {
  std::deque<uint8_t> in, out;
  void begin(long) {}
  int available() { return (int)in.size(); }
  int read() { if (in.empty()) return -1; int c = in.front(); in.pop_front(); return c; }
  int peek() { return in.empty() ? -1 : in.front(); }
  void write(uint8_t b) { out.push_back(b); }
  void write(const uint8_t *b, size_t n) { for (size_t i = 0; i < n; i++) out.push_back(b[i]); }
  void print(const char *s) { while (*s) out.push_back((uint8_t)*s++); }
} Serial;

// ---------------- firmware ----------------
#define LPTUSB_SIM
#include "../firmware/LPTUSB/LPTUSB.ino"

// ---------------- fake cartridge ----------------
// Cartridge side of the protocol: when D4 goes high, read the nibble from D0..D3,
// put the reply nibble on SLCT/PE/ACK/BUSY and raise ERROR.
// When D4 goes low, lower ERROR.
static bool cartAlive = true;
static int  cartErr = 0, cartNib = 0, cartLastFlag = 0;
static std::vector<uint8_t> cartRx;     // received nibbles
static uint8_t replyFor(uint8_t n) { return (uint8_t)((n * 7 + 3) & 0x0F); }

static void cartTick() {
  int d = 0;
  for (int i = 0; i < 5; i++) if (PIN_DATA[i] != NC && pinOut[PIN_DATA[i]]) d |= 1 << i;
  int flag = (d >> 4) & 1;
  if (!cartAlive) return;
  if (flag && !cartLastFlag) { cartRx.push_back(d & 0x0F); cartNib = replyFor(d & 0x0F); cartErr = 1; }
  if (!flag && cartLastFlag) { cartErr = 0; }
  cartLastFlag = flag;
}

int digitalRead(int p) {
  simMillis++;                          // every read advances the time
  if (pinModeTab[p] == OUTPUT) return pinOut[p];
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
  CHECK(id == "LPTUSB4\n", "ID is '%s'", id.c_str());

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

  printf(fails ? "\n%d FAILURES\n" : "\nALL OK\n", fails);
  return fails ? 1 : 0;
}
