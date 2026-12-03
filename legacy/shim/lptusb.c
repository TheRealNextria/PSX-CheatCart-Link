/*
  LPTUSB.dll - replaces _inp/_outp from MSVCRT so that old Win9x software
  that accesses the parallel port directly works through an ATmega32u4 over
  USB. All other MSVCRT functions are forwarded (see lptusb.def).

  Build as 32-bit (MinGW i686): see build.sh / build.bat
*/
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>

#define ID_STRING "LPTUSB"
static int g_fwVersion;      /* 1 = registers only, 2 = also fast 'X' command */
static int g_fast;           /* Fast=1 in ini: redirect GSPro's byte functions */
static int g_fastHooked;
static int g_block;          /* Block=1 in ini: fetch receive loops in blocks */

static CRITICAL_SECTION g_cs;
static HANDLE g_com = INVALID_HANDLE_VALUE;
static unsigned char g_buf[1024];
static volatile LONG g_len;
static int g_started;
static DWORD g_lastTry;
static int g_triedOnce;
static int g_warned;
static char g_dir[MAX_PATH];
static char g_iniPath[MAX_PATH];
static char g_portCfg[64];
static char g_portName[64];
static FILE *g_log;
static LARGE_INTEGER g_qpf, g_t0;
static HANDLE g_thread;
static volatile LONG g_stop;
static int g_rpmHooked;
static int g_xlinkHooked;    /* X-Link 95 _inp/_outp patched */
/* last known register values (data, status, control) */
static unsigned char g_shadow[3] = { 0x00, 0x7F, 0xCC };

/* ------------------------------------------------------------------ */
/* logging                                                              */

static void log_line(char op, unsigned port, unsigned val)
{
    LARGE_INTEGER now;
    double ms;
    if (!g_log) return;
    QueryPerformanceCounter(&now);
    ms = (double)(now.QuadPart - g_t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart;
    fprintf(g_log, "%12.3f %c %03X %02X\n", ms, op, port & 0xFFFF, val & 0xFF);
}

static void log_text(const char *s)
{
    if (g_log) fprintf(g_log, "# %s\n", s);
}

/* ------------------------------------------------------------------ */
/* serial port                                                          */

static void com_close(void)
{
    if (g_com != INVALID_HANDLE_VALUE) {
        CloseHandle(g_com);
        g_com = INVALID_HANDLE_VALUE;
        log_text("connection closed");
    }
    g_len = 0;
}

static int com_write(HANDLE h, const void *p, DWORD n)
{
    DWORD w = 0;
    if (!WriteFile(h, p, n, &w, NULL)) return 0;
    return w == n;
}

/* read until '\n' or timeout; returns 1 if the ID matches */
static int check_id(HANDLE h)
{
    char resp[32];
    int attempt;
    for (attempt = 0; attempt < 3; attempt++) {
        int n = 0;
        PurgeComm(h, PURGE_RXCLEAR);
        if (!com_write(h, "?", 1)) return 0;
        while (n < (int)sizeof(resp) - 1) {
            DWORD r = 0;
            char c;
            if (!ReadFile(h, &c, 1, &r, NULL) || r != 1) break;
            resp[n++] = c;
            if (c == '\n') break;
        }
        resp[n] = 0;
        {
            char *p = strstr(resp, ID_STRING);
            if (p) {
                g_fwVersion = p[6] - '0';
                if (g_fwVersion < 1 || g_fwVersion > 9) g_fwVersion = 1;
                return 1;
            }
        }
        Sleep(50);
    }
    return 0;
}

static HANDLE try_open(const char *name)
{
    char path[80];
    HANDLE h;
    DCB dcb;
    COMMTIMEOUTS to;

    _snprintf(path, sizeof(path), "\\\\.\\%s", name);
    path[sizeof(path) - 1] = 0;
    h = CreateFileA(path, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, 0, NULL);
    if (h == INVALID_HANDLE_VALUE) return h;

    SetupComm(h, 4096, 4096);
    memset(&dcb, 0, sizeof(dcb));
    dcb.DCBlength = sizeof(dcb);
    GetCommState(h, &dcb);
    dcb.BaudRate = 115200;          /* never 1200: that starts the bootloader */
    dcb.ByteSize = 8;
    dcb.Parity = NOPARITY;
    dcb.StopBits = ONESTOPBIT;
    dcb.fBinary = TRUE;
    dcb.fParity = FALSE;
    dcb.fOutxCtsFlow = FALSE;
    dcb.fOutxDsrFlow = FALSE;
    dcb.fDsrSensitivity = FALSE;
    dcb.fOutX = FALSE;
    dcb.fInX = FALSE;
    dcb.fNull = FALSE;
    dcb.fAbortOnError = FALSE;
    dcb.fDtrControl = DTR_CONTROL_ENABLE;   /* the 32u4 only sends data with DTR on */
    dcb.fRtsControl = RTS_CONTROL_ENABLE;
    if (!SetCommState(h, &dcb)) { CloseHandle(h); return INVALID_HANDLE_VALUE; }

    memset(&to, 0, sizeof(to));
    to.ReadIntervalTimeout = 0;
    to.ReadTotalTimeoutMultiplier = 0;
    to.ReadTotalTimeoutConstant = 300;
    to.WriteTotalTimeoutMultiplier = 0;
    to.WriteTotalTimeoutConstant = 1000;
    SetCommTimeouts(h, &to);
    PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR);
    Sleep(20);

    if (!check_id(h)) { CloseHandle(h); return INVALID_HANDLE_VALUE; }
    strncpy(g_portName, name, sizeof(g_portName) - 1);
    return h;
}

/* scan all COM ports via HKLM\HARDWARE\DEVICEMAP\SERIALCOMM */
static HANDLE auto_detect(void)
{
    HKEY key;
    DWORD i;
    HANDLE h = INVALID_HANDLE_VALUE;
    if (RegOpenKeyExA(HKEY_LOCAL_MACHINE, "HARDWARE\\DEVICEMAP\\SERIALCOMM", 0,
                      KEY_READ, &key) != ERROR_SUCCESS)
        return h;
    for (i = 0; h == INVALID_HANDLE_VALUE; i++) {
        char vname[256], data[64];
        DWORD vlen = sizeof(vname), dlen = sizeof(data) - 1, type;
        LONG rc = RegEnumValueA(key, i, vname, &vlen, NULL, &type, (BYTE *)data, &dlen);
        if (rc == ERROR_NO_MORE_ITEMS) break;
        if (rc != ERROR_SUCCESS || type != REG_SZ) continue;
        data[dlen] = 0;
        /* skip classic motherboard ports and Bluetooth */
        if (strstr(vname, "BthModem") || strstr(vname, "\\Serial")) continue;
        h = try_open(data);
    }
    RegCloseKey(key);
    return h;
}

/* resend the shadow values so the board is in the same state */
static void resync_locked(void)
{
    unsigned char b[6];
    b[0] = 'W'; b[1] = 2; b[2] = g_shadow[2];
    b[3] = 'W'; b[4] = 0; b[5] = g_shadow[0];
    if (!com_write(g_com, b, sizeof(b))) com_close();
}

static int ensure_conn_locked(void)
{
    char msg[256];
    if (g_com != INVALID_HANDLE_VALUE) return 1;
    if (g_triedOnce && GetTickCount() - g_lastTry < 2000) return 0;
    g_triedOnce = 1;
    g_lastTry = GetTickCount();

    if (_stricmp(g_portCfg, "auto") == 0 || g_portCfg[0] == 0)
        g_com = auto_detect();
    else
        g_com = try_open(g_portCfg);

    if (g_com != INVALID_HANDLE_VALUE) {
        _snprintf(msg, sizeof(msg), "connected to %s", g_portName);
        msg[sizeof(msg) - 1] = 0;
        log_text(msg);
        g_warned = 0;
        resync_locked();
        return g_com != INVALID_HANDLE_VALUE;
    }

    if (!g_warned) {
        g_warned = 1;
        log_text("adapter not found");
        _snprintf(msg, sizeof(msg),
                  "LPTUSB adapter not found (Port=%s).\n\n"
                  "Check that the Pro Micro is connected and that the\n"
                  "COM port in LPTUSB.ini is correct.\n\n"
                  "Searching again every 2 seconds.",
                  g_portCfg);
        msg[sizeof(msg) - 1] = 0;
        MessageBoxA(NULL, msg, "LPTUSB", MB_OK | MB_ICONWARNING | MB_TASKMODAL);
    }
    return 0;
}

static void flush_locked(void)
{
    LONG n = g_len;
    if (n == 0) return;
    g_len = 0;
    if (g_com == INVALID_HANDLE_VALUE) return;
    if (!com_write(g_com, g_buf, (DWORD)n)) com_close();
}

static void queue_locked(const unsigned char *b, int n)
{
    if (g_len + n > (LONG)sizeof(g_buf)) flush_locked();
    memcpy(g_buf + g_len, b, n);
    g_len += n;
}

/* Collect buffer for GSPro's send loops (0x40a176): the bytes go to the
   firmware as an 'S' block. Must always be sent before any other port
   access, so the order is preserved. */
static unsigned char g_sq[256];
static volatile LONG g_sqLen;
/* bytes sent as 'S' since the adapter's last reply; the adapter processes
   those first, so a timeout must allow for them */
static LONG g_sOutstanding;

static void send_flush_locked(void)
{
    unsigned char hdr[3];
    if (g_sqLen == 0) return;
    if (g_com != INVALID_HANDLE_VALUE) {
        hdr[0] = 'S';
        hdr[1] = (unsigned char)(g_sqLen & 0xFF);
        hdr[2] = (unsigned char)(g_sqLen >> 8);
        queue_locked(hdr, 3);
        queue_locked(g_sq, (int)g_sqLen);
        if (g_log) fprintf(g_log, "%12s S %ld bytes\n", "", (long)g_sqLen);
        g_sOutstanding += g_sqLen;
    }
    g_sqLen = 0;
    flush_locked();
}

/* background thread: sends buffered writes when nothing is being read */
static DWORD WINAPI flush_thread(LPVOID p)
{
    unsigned tick = 0;
    (void)p;
    while (!g_stop) {
        Sleep(2);
        if (g_log && ++tick % 500 == 0) {     /* about once a second */
            EnterCriticalSection(&g_cs);
            fflush(g_log);
            LeaveCriticalSection(&g_cs);
        }
        if (g_len > 0 || g_sqLen > 0) {
            EnterCriticalSection(&g_cs);
            send_flush_locked();
            flush_locked();
            LeaveCriticalSection(&g_cs);
        }
    }
    return 0;
}

/* ------------------------------------------------------------------ */
/* initialisation                                                       */

static void start_once(void)
{
    char *slash;
    int logOn;
    if (g_started) return;
    g_started = 1;

    QueryPerformanceFrequency(&g_qpf);
    QueryPerformanceCounter(&g_t0);
    (void)slash;

    GetPrivateProfileStringA("LPTUSB", "Port", "auto", g_portCfg, sizeof(g_portCfg), g_iniPath);
    logOn = GetPrivateProfileIntA("LPTUSB", "Log", 0, g_iniPath);
    if (logOn) {
        char logPath[MAX_PATH], logName[MAX_PATH];
        GetPrivateProfileStringA("LPTUSB", "LogFile", "lptusb.log", logName, sizeof(logName), g_iniPath);
        if (strchr(logName, ':') || logName[0] == '\\')
            strncpy(logPath, logName, sizeof(logPath) - 1);
        else
            _snprintf(logPath, sizeof(logPath), "%s%s", g_dir, logName);
        logPath[sizeof(logPath) - 1] = 0;
        g_log = fopen(logPath, "w");
        if (g_log) {
            setvbuf(g_log, NULL, _IOFBF, 1 << 16);
            fprintf(g_log, "# LPTUSB log  (time in ms, W/R, port, value)\n");
            fprintf(g_log, "# BIOS address hook (ReadProcessMemory): %s\n",
                    g_rpmHooked ? "active" : "NOT active");
            fprintf(g_log, "# fast mode (Fast=%d): %s, block mode (Block=%d)\n", g_fast,
                    g_fastHooked ? "active" : "not active", g_block);
            fprintf(g_log, "# X-Link 95 port hooks: %s\n",
                    g_xlinkHooked ? "active" : "not active");
        }
    }
    g_thread = CreateThread(NULL, 0, flush_thread, NULL, 0, NULL);
}

/* 0 = data, 1 = status, 2 = control, -1 = not an LPT register */
static int map_port(unsigned port)
{
    static const unsigned bases[] = { 0x378, 0x278, 0x3BC };
    int i;
    for (i = 0; i < 3; i++)
        if (port >= bases[i] && port < bases[i] + 3) return (int)(port - bases[i]);
    return -1;
}

/* ------------------------------------------------------------------ */
/* the replacements for _inp / _outp                                    */

int __cdecl lpt_outp(unsigned short port, int value)
{
    int reg = map_port(port);
    unsigned char b[3];
    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    log_line('W', port, (unsigned)value);
    if (reg == 0 || reg == 2) {
        g_shadow[reg] = (unsigned char)value;
        if (ensure_conn_locked()) {
            b[0] = 'W'; b[1] = (unsigned char)reg; b[2] = (unsigned char)value;
            queue_locked(b, 3);
        }
    }
    LeaveCriticalSection(&g_cs);
    return value;
}

int __cdecl lpt_inp(unsigned short port)
{
    int reg = map_port(port);
    unsigned v = 0xFF;
    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    if (reg >= 0) {
        v = (reg == 1) ? 0xFF : g_shadow[reg];
        if (ensure_conn_locked()) {
            unsigned char b[2], r = 0;
            DWORD got = 0;
            b[0] = 'R'; b[1] = (unsigned char)reg;
            queue_locked(b, 2);
            flush_locked();
            if (g_com != INVALID_HANDLE_VALUE) {
                if (ReadFile(g_com, &r, 1, &got, NULL) && got == 1) {
                    v = r;
                    g_shadow[reg] = r;
                } else {
                    log_text("no reply from adapter");
                    com_close();
                }
            }
        }
    }
    log_line('R', port, v);
    LeaveCriticalSection(&g_cs);
    return (int)v;
}

/* ------------------------------------------------------------------ */
/* fast mode: redirect GSPro's byte functions to the firmware's 'X'     */
/* command (1 USB round trip per byte instead of 6-8).                  */
/* The addresses only apply to GSPro / PSX Utilities 1.05; the bytes    */
/* are checked before anything is patched.                              */

#define GS_BYTE_ADDR      0x40b00f   /* exchange byte, waits forever    */
#define GS_BYTE_TMO_ADDR  0x40b0fa   /* exchange byte with timeout      */
#define GS_MODE           (*(volatile int *)0x41df18)  /* 0 = LPT, 1 = ISA comms link */
typedef int (__cdecl *GSFN)(int);
#define GS_COMMS_BYTE     ((GSFN)0x40af4d)
#define GS_COMMS_BYTE_TMO ((GSFN)0x40afa1)

#define FAST_TMO_MS       5          /* timeout per step for 0x40b0fa */
#define INFINITE_GIVEUP   30000      /* abort "infinite" waits after 30 s */

static int g_warnedFw;

static int fast_xchg(int b, unsigned char tmo)
{
    unsigned char cmd[3], r[2];
    int have = 0, result = 0, sentAbort = 0;
    DWORD start;

    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    if (ensure_conn_locked()) {
        if (g_fwVersion < 2) {
            if (!g_warnedFw) {
                g_warnedFw = 1;
                log_text("firmware too old for fast mode");
                MessageBoxA(NULL,
                    "The firmware on the Pro Micro is too old for fast mode.\n"
                    "Flash the new LPTUSB.ino, or set Fast=0 in LPTUSB.ini.",
                    "LPTUSB", MB_OK | MB_ICONWARNING | MB_TASKMODAL);
            }
        } else {
            cmd[0] = 'X'; cmd[1] = (unsigned char)b; cmd[2] = tmo;
            queue_locked(cmd, 3);
            flush_locked();
            start = GetTickCount();
            while (have < 2 && g_com != INVALID_HANDLE_VALUE) {
                DWORD n = 0, waited;
                if (!ReadFile(g_com, r + have, 2 - have, &n, NULL)) { com_close(); break; }
                have += (int)n;
                if (n) continue;
                waited = GetTickCount() - start;
                if (tmo && waited > 4u * tmo + 1000 + 20u * (DWORD)g_sOutstanding) {
                    log_text("X: no reply from adapter");
                    com_close();
                } else if (!tmo && !sentAbort && waited > INFINITE_GIVEUP) {
                    unsigned char esc = 0x1B;
                    log_text("X: cartridge not responding for 30 s, aborted");
                    sentAbort = 1;
                    if (!com_write(g_com, &esc, 1)) com_close();
                } else if (sentAbort && waited > INFINITE_GIVEUP + 2000) {
                    com_close();
                }
            }
            if (have == 2) { result = r[0]; g_sOutstanding = 0; }
            if (g_log) {
                LARGE_INTEGER now;
                QueryPerformanceCounter(&now);
                fprintf(g_log, "%12.3f X %02X -> %02X %s\n",
                        (double)(now.QuadPart - g_t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart,
                        b & 0xFF, result,
                        have == 2 ? (r[1] ? "ok" : "timeout") : "ERROR");
            }
        }
    }
    LeaveCriticalSection(&g_cs);
    return result;
}

/* ------------------------------------------------------------------ */
/* block mode: recognise GSPro's receive loops ("send 0, keep reply, N    */
/* times") by their return address, read the loop counter from GSPro's    */
/* stack frame and fetch those bytes at once with firmware command 'B'.    */

#define PF_MAX 4096
/* ---- sending ---- */
/* g_sendSites and g_send32Callers: all places where GSPro ignores the reply,
   found automatically with tools/analyse/gen_sites_h.py. */
#include "gs_sites.h"

#define GS_SEND32_LAST   0x40b335            /* 4th byte in 0x40b2fc; eax goes back to the caller */
#define GS_UPGRADE_LO    0x40e000            /* cartridge upgrade: always as original */
#define GS_UPGRADE_HI    0x410000

static int in_list(const DWORD *list, size_t n, DWORD v)
{
    size_t i;
    for (i = 0; i < n; i++) if (list[i] == v) return 1;
    return 0;
}

/* Walk a few stack frames up: does this call come from the upgrade code? */
static int called_from_upgrade(BYTE *ebp)
{
    int k;
    for (k = 0; k < 4 && ebp; k++) {
        DWORD r = *(DWORD *)(ebp + 4);
        BYTE *next = *(BYTE **)ebp;
        if (r >= GS_UPGRADE_LO && r < GS_UPGRADE_HI) return 1;
        if (next <= ebp || next > ebp + 0x100000) break;
        ebp = next;
    }
    return 0;
}

/* ret = return address in GSPro, ebp = stack frame of the function that called 0x40b00f */
static int is_send_site(DWORD ret, BYTE *ebp)
{
    if (called_from_upgrade(ebp)) return 0;
    if (in_list(g_sendSites, sizeof(g_sendSites) / sizeof(g_sendSites[0]), ret)) return 1;
    if (ret == GS_SEND32_LAST)              /* reply goes back to whoever called 0x40b2fc */
        return in_list(g_send32Callers, sizeof(g_send32Callers) / sizeof(g_send32Callers[0]),
                       *(DWORD *)(ebp + 4));
    return 0;
}

/* ---- receiving ---- */
typedef struct {
    DWORD ret;      /* address after the call to 0x40b00f */
    int   grp;      /* call sites in the same group share a fetched block */
    int   kind;     /* 0: [ebp+a]  1: [ebp+a]-[ebp+b]  2: k-[ebp+a]  3: video (see video_remaining) */
    int   a, b, k;
} RXSITE;

/* All loops without port access between iterations (checked in the disassembly). */
static const RXSITE g_sites[] = {
    { 0x40a09a,  1, 0,  0x0c,     0,    0 },   /* to file (fputc), counter counting down */
    { 0x41544d,  2, 0,  0x0c,     0,    0 },   /* to file (fputc), counter counting down */
    { 0x40327b,  3, 1, -0x10, -0x1c,    0 },   /* to buffer, i < n */
    { 0x4077dd,  4, 1, -0x24, -0x1c,    0 },   /* to buffer, i < n */
    { 0x410773,  5, 1, -0x48, -0x4c,    0 },   /* version text, i < n */
    { 0x406abf,  6, 2, -0x08,     0, 0x40 },   /* 64 bytes */
    { 0x406b49,  7, 2, -0x0c,     0, 0x14 },   /* 20 bytes */
    /* Grab Video Image (0x408b89): per row x < width pixels, then for 24 bit
       another 64x2 padding bytes. A block runs to the end of the row. */
    { 0x408bd1, 10, 3, 0, 0, 0 },              /* 16 bit, 1st byte of pixel */
    { 0x408bde, 10, 3, 0, 0, 0 },              /* 16 bit, 2nd byte */
    { 0x408ca0, 10, 3, 0, 0, 0 },              /* 24 bit, 1st byte */
    { 0x408cad, 10, 3, 0, 0, 0 },              /* 24 bit, 2nd byte */
    { 0x408cba, 10, 3, 0, 0, 0 },              /* 24 bit, 3rd byte */
    { 0x408d3b, 10, 3, 0, 0, 0 },              /* padding, 1st of pair */
    { 0x408d45, 10, 3, 0, 0, 0 },              /* padding, 2nd of pair */
};

static unsigned char g_pf[PF_MAX];
static int g_pfPos, g_pfLen;
static int g_pfGrp;

static const RXSITE *find_rx(DWORD ret)
{
    size_t i;
    for (i = 0; i < sizeof(g_sites) / sizeof(g_sites[0]); i++)
        if (g_sites[i].ret == ret) return &g_sites[i];
    return NULL;
}

/* remaining bytes in the current row of Grab Video Image */
static int video_remaining(DWORD ret, BYTE *ebp)
{
    int x   = *(int *)(ebp - 0x74);   /* pixel index, or index in the padding loop */
    int w   = *(int *)(ebp + 0x0c);   /* width */
    int bpp = *(int *)(ebp + 0x14);   /* 16 or 24 */
    if (w <= 0 || w > 4096 || x < 0) return 0;
    switch (ret) {
    /* Padding (64x2 bytes) only for 24 bit: "cmp [ebp+0x14],0x18 / jne 0x408d4a". */
    case 0x408bd1: return bpp == 16 ? (w - x) * 2           : 0;
    case 0x408bde: return bpp == 16 ? (w - x) * 2 - 1       : 0;
    case 0x408ca0: return bpp == 24 ? (w - x) * 3 + 128     : 0;
    case 0x408cad: return bpp == 24 ? (w - x) * 3 - 1 + 128 : 0;
    case 0x408cba: return bpp == 24 ? (w - x) * 3 - 2 + 128 : 0;
    case 0x408d3b: return bpp == 24 && x < 0x40 ? (0x40 - x) * 2     : 0;
    case 0x408d45: return bpp == 24 && x < 0x40 ? (0x40 - x) * 2 - 1 : 0;
    }
    return 0;
}

static int site_remaining(const RXSITE *s, DWORD ret, BYTE *ebp)
{
    int n;
    if (s->kind == 0)      n = *(int *)(ebp + s->a);
    else if (s->kind == 1) n = *(int *)(ebp + s->a) - *(int *)(ebp + s->b);
    else if (s->kind == 2) n = s->k - *(int *)(ebp + s->a);
    else                   n = video_remaining(ret, ebp);
    return (n > 0 && n < 0x1000000) ? n : 0;
}

/* fetches n bytes with 'B'; 1 = success, 0 = not possible/failed */
static int block_recv(int n)
{
    unsigned char cmd[3];
    int have = 0, need = n + 1, ok = 0, sentAbort = 0;
    DWORD last;
    static unsigned char tmp[PF_MAX + 1];
    LARGE_INTEGER t0, t1;

    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    if (!ensure_conn_locked() || g_fwVersion < 3) { LeaveCriticalSection(&g_cs); return 0; }
    QueryPerformanceCounter(&t0);
    cmd[0] = 'B'; cmd[1] = (unsigned char)(n & 0xFF); cmd[2] = (unsigned char)(n >> 8);
    queue_locked(cmd, 3);
    flush_locked();
    last = GetTickCount();
    while (have < need && g_com != INVALID_HANDLE_VALUE) {
        DWORD got = 0;
        if (!ReadFile(g_com, tmp + have, (DWORD)(need - have), &got, NULL)) { com_close(); break; }
        if (got) { have += (int)got; last = GetTickCount(); continue; }
        if (!sentAbort && GetTickCount() - last > INFINITE_GIVEUP) {
            unsigned char esc = 0x1B;
            log_text("B: cartridge not responding for 30 s, aborted");
            sentAbort = 1;
            last = GetTickCount();
            if (!com_write(g_com, &esc, 1)) com_close();
        } else if (sentAbort && GetTickCount() - last > 3000) {
            com_close();
        }
    }
    if (have == need) {
        g_sOutstanding = 0;
        memcpy(g_pf, tmp, (size_t)n);
        ok = tmp[n] == 1;
    }
    QueryPerformanceCounter(&t1);
    if (g_log) fprintf(g_log, "%12.3f B %d bytes -> %s (%.1f ms)\n",
                       (double)(t0.QuadPart - g_t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart,
                       n, have == need ? (ok ? "ok" : "aborted") : "ERROR",
                       (double)(t1.QuadPart - t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart);
    LeaveCriticalSection(&g_cs);
    return have == need;
}

/* frame pointer needed: used to read the caller's (GSPro's) stack frame */
__attribute__((noinline, optimize("no-omit-frame-pointer")))
static int __cdecl gs_byte(int b)
{
    DWORD ret = (DWORD)__builtin_return_address(0);
    BYTE *callerEbp = *(BYTE **)__builtin_frame_address(0);

    if (GS_MODE) return GS_COMMS_BYTE(b);

    if (g_pfPos < g_pfLen) {
        const RXSITE *s = find_rx(ret);
        if (s && s->grp == g_pfGrp && (b & 0xFF) == 0) return g_pf[g_pfPos++];
        /* should not happen: the loop stopped earlier than the counter said */
        EnterCriticalSection(&g_cs);
        if (g_log) fprintf(g_log, "# WARNING: block not fully used (%d of %d, call %06lX)\n",
                           g_pfPos, g_pfLen, (unsigned long)ret);
        LeaveCriticalSection(&g_cs);
        g_pfPos = g_pfLen = 0;
    }

    /* send site: the reply is ignored, so collect and send as a block */
    if (g_block && is_send_site(ret, callerEbp)) {
        int queued = 0;
        EnterCriticalSection(&g_cs);
        start_once();
        if (ensure_conn_locked() && g_fwVersion >= 4) {
            g_sq[g_sqLen++] = (unsigned char)b;
            if (g_sqLen == (LONG)sizeof(g_sq)) send_flush_locked();
            queued = 1;
        }
        LeaveCriticalSection(&g_cs);
        if (queued) return 0;
    }

    if (g_block && (b & 0xFF) == 0) {
        const RXSITE *s = find_rx(ret);
        int rem = s ? site_remaining(s, ret, callerEbp) : 0;
        if (rem >= 2) {
            int n = rem > PF_MAX ? PF_MAX : rem;
            if (block_recv(n)) {
                g_pfGrp = s->grp;
                g_pfLen = n;
                g_pfPos = 1;
                return g_pf[0];
            }
        }
    }
    return fast_xchg(b, 0);
}

static int __cdecl gs_byte_tmo(int b)
{
    if (GS_MODE) return GS_COMMS_BYTE_TMO(b);
    return fast_xchg(b, FAST_TMO_MS);
}

static const unsigned char GS_PROLOGUE[11] =
    { 0x55, 0x8B, 0xEC, 0x56, 0x83, 0x3D, 0x18, 0xDF, 0x41, 0x00, 0x00 };

static void write_jmp(BYTE *at, void *to)
{
    DWORD old;
    if (!VirtualProtect(at, 5, PAGE_EXECUTE_READWRITE, &old)) return;
    at[0] = 0xE9;
    *(DWORD *)(at + 1) = (DWORD)((BYTE *)to - (at + 5));
    VirtualProtect(at, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), at, 5);
}

static void install_fast_hooks(void)
{
    BYTE *base = (BYTE *)GetModuleHandleA(NULL);
    IMAGE_NT_HEADERS *nt;
    if (base != (BYTE *)0x400000) return;
    nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    if (nt->OptionalHeader.SizeOfImage < 0x1F000) return;
    if (memcmp((void *)GS_BYTE_ADDR, GS_PROLOGUE, sizeof(GS_PROLOGUE)) != 0) return;
    if (memcmp((void *)GS_BYTE_TMO_ADDR, GS_PROLOGUE, sizeof(GS_PROLOGUE)) != 0) return;
    write_jmp((BYTE *)GS_BYTE_ADDR, (void *)gs_byte);
    write_jmp((BYTE *)GS_BYTE_TMO_ADDR, (void *)gs_byte_tmo);
    g_fastHooked = 1;
}

/* ------------------------------------------------------------------ */
/* emulate the BIOS data area                                           */
/* GSPro reads the LPT1 address with ReadProcessMemory at address 0x408 */
/* (BIOS data area). That worked on Win9x; on Windows 11 it fails and   */
/* the address stays random. We intercept that call.                    */

typedef BOOL (WINAPI *RPM_FN)(HANDLE, LPCVOID, LPVOID, SIZE_T, SIZE_T *);
static RPM_FN g_realRPM;

static BOOL WINAPI fake_RPM(HANDLE proc, LPCVOID addr, LPVOID buf, SIZE_T n, SIZE_T *got)
{
    ULONG_PTR a = (ULONG_PTR)addr;
    if (a >= 0x400 && a < 0x500 && n <= 0x500 - a) {
        unsigned char bda[0x100];
        memset(bda, 0, sizeof(bda));
        bda[0x08] = 0x78; bda[0x09] = 0x03;     /* LPT1 = 0x378 */
        bda[0x0A] = 0x78; bda[0x0B] = 0x02;     /* LPT2 = 0x278 */
        bda[0x0C] = 0xBC; bda[0x0D] = 0x03;     /* LPT3 = 0x3BC */
        memcpy(buf, bda + (a - 0x400), n);
        if (got) *got = n;
        return TRUE;
    }
    return g_realRPM(proc, addr, buf, n, got);
}

/* replace one function in the exe's import table; returns 1 if done */
static int hook_iat(const char *dll, const char *func, void *repl)
{
    BYTE *base = (BYTE *)GetModuleHandleA(NULL);
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    IMAGE_NT_HEADERS *nt;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    DWORD rva;

    if (!base || dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    rva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (!rva) return 0;
    for (imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + rva); imp->Name; imp++) {
        IMAGE_THUNK_DATA *names, *iat;
        if (_stricmp((char *)(base + imp->Name), dll) != 0) continue;
        if (!imp->OriginalFirstThunk) continue;
        names = (IMAGE_THUNK_DATA *)(base + imp->OriginalFirstThunk);
        iat = (IMAGE_THUNK_DATA *)(base + imp->FirstThunk);
        for (; names->u1.AddressOfData; names++, iat++) {
            IMAGE_IMPORT_BY_NAME *ibn;
            DWORD old;
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            ibn = (IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData);
            if (strcmp((char *)ibn->Name, func) != 0) continue;
            if (!VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), PAGE_READWRITE, &old))
                return 0;
            iat->u1.Function = (ULONG_PTR)repl;
            VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), old, &old);
            return 1;
        }
    }
    return 0;
}

/* replace ReadProcessMemory in the exe's import table */
static void hook_rpm(void)
{
    g_realRPM = (RPM_FN)GetProcAddress(GetModuleHandleA("kernel32.dll"), "ReadProcessMemory");
    g_rpmHooked = hook_iat("KERNEL32.dll", "ReadProcessMemory", (void *)fake_RPM);
}

/* ------------------------------------------------------------------ */
/* X-Link 95 (FCD, for the Xplorer cartridge)                           */
/* Xlink95.exe has the C runtime linked in statically, so it does not   */
/* import _inp/_outp. Its own copies are patched with a jmp to ours.    */
/* The exe loads this DLL as XLUSB.dll (its WINMM.dll import renamed).  */

#define XL_OUTP_ADDR 0x4296c0
#define XL_INP_ADDR  0x4296f0

/* xor eax,eax / mov dx,[esp+4] / mov al,[esp+8] / out dx,al / ret */
static const unsigned char XL_OUTP_CODE[13] =
    { 0x33, 0xC0, 0x66, 0x8B, 0x54, 0x24, 0x04, 0x8A, 0x44, 0x24, 0x08, 0xEE, 0xC3 };
/* xor eax,eax / mov dx,[esp+4] / in al,dx / ret */
static const unsigned char XL_INP_CODE[9] =
    { 0x33, 0xC0, 0x66, 0x8B, 0x54, 0x24, 0x04, 0xEC, 0xC3 };

/* The exe pushes the port as a full dword after loading only ax, and the
   value after loading only al: mask both. */
static int __cdecl xl_outp(unsigned port, unsigned value)
{
    lpt_outp((unsigned short)(port & 0xFFFF), (int)(value & 0xFF));
    return (int)(value & 0xFF);
}

static int __cdecl xl_inp(unsigned port)
{
    return lpt_inp((unsigned short)(port & 0xFFFF)) & 0xFF;
}

/* X-Link stores its port ("Comport" = "378" / "3BC") under
   HKEY_USERS\FCD\X-Link95. Windows NT does not allow creating keys directly
   under HKEY_USERS, so the read fails and X-Link later re-initialises the
   port from an empty string (= port 0), which gives a comms error on every
   command after the first. Redirect HKEY_USERS to HKEY_CURRENT_USER, and
   create the value with the default "378" if it does not exist yet. */
static LONG WINAPI xl_RegCreateKeyExA(HKEY key, LPCSTR sub, DWORD res, LPSTR cls, DWORD opt,
                                      REGSAM sam, LPSECURITY_ATTRIBUTES sa, PHKEY out, LPDWORD disp)
{
    if (key == HKEY_USERS) key = HKEY_CURRENT_USER;
    return RegCreateKeyExA(key, sub, res, cls, opt, sam, sa, out, disp);
}

static LONG WINAPI xl_RegOpenKeyExA(HKEY key, LPCSTR sub, DWORD opt, REGSAM sam, PHKEY out)
{
    if (key == HKEY_USERS) key = HKEY_CURRENT_USER;
    return RegOpenKeyExA(key, sub, opt, sam, out);
}

static void install_xlink_registry(void)
{
    HKEY k;
    hook_iat("ADVAPI32.dll", "RegCreateKeyExA", (void *)xl_RegCreateKeyExA);
    hook_iat("ADVAPI32.dll", "RegOpenKeyExA", (void *)xl_RegOpenKeyExA);
    if (RegCreateKeyExA(HKEY_CURRENT_USER, "FCD\\X-Link95", 0, NULL, 0, KEY_READ | KEY_WRITE,
                        NULL, &k, NULL) == ERROR_SUCCESS) {
        char v[16];
        DWORD n = sizeof(v), type;
        if (RegQueryValueExA(k, "Comport", NULL, &type, (BYTE *)v, &n) != ERROR_SUCCESS || n <= 1)
            RegSetValueExA(k, "Comport", 0, REG_SZ, (const BYTE *)"378", 4);
        RegCloseKey(k);
    }
}

/* ---- fast mode for X-Link: the Pro Micro does the Xplorer handshake ---- */
/* Xlink95.exe functions (thiscall, this = 0x4b7280 or similar):            */
/*   0x4130b0 send byte (1 arg, ret 4)                                      */
/*   0x4157e0 receive byte (no args), returns byte or -1                    */
/*   0x415240 receive n bytes (n, buf, sum*), returns al = 1 ok / 0 failed  */
#define XL_SEND_ADDR    0x4130b0
#define XL_RECV1_ADDR   0x4157e0
#define XL_RECVN_ADDR   0x415240
#define XL_FAILED       (*(volatile unsigned char *)0x4a2154)  /* 1 = comms failed */
#define XL_NO_PROGRESS  (*(volatile unsigned char *)0x4a2030)
#define XL_CART_VER     (*(volatile int *)0x4b7010)
#define XL_APP          ((void *)0x4ae120)
typedef void (__fastcall *XLTHIS)(void *ecx, void *edx);
#define XL_COMMS_ERROR  ((XLTHIS)0x410870)                     /* shows "comms error" */
#define XL_PROGRESS     ((XLTHIS)0x410810)
#define XL_SEND_TMO     50       /* 'x': 5 s per handshake step */
#define XL_GIVEUP_MS    10000    /* no data for 10 s while receiving: abort */

static const unsigned char XL_SEND_CODE[8]  = { 0xA0, 0x54, 0x21, 0x4A, 0x00, 0x56, 0x3C, 0x01 };
static const unsigned char XL_RECV1_CODE[8] = { 0xA0, 0x54, 0x21, 0x4A, 0x00, 0x53, 0xBB, 0x01 };
static const unsigned char XL_RECVN_CODE[8] = { 0x83, 0xEC, 0x30, 0x8B, 0x41, 0x1C, 0x53, 0x55 };

static int g_xlFastHooked;
static unsigned char g_xlBuf[PF_MAX + 1];

static int xl_fw_ok_locked(void)
{
    return ensure_conn_locked() && g_fwVersion >= 6;
}

/* register-level fallback (old firmware): same steps as X-Link itself */
static int xl_ack(void) { return (lpt_inp(0x379) >> 6) & 1; }
static int xl_bits(void)
{
    int s = lpt_inp(0x379);
    return ((s >> 4) & 3) | (((~s) >> 5) & 4);
}
static int xl_wait_ack(int want)
{
    DWORD t0 = GetTickCount();
    while (xl_ack() != want)
        if (GetTickCount() - t0 > XL_GIVEUP_MS || g_com == INVALID_HANDLE_VALUE) return 0;
    return 1;
}

static void __fastcall xl_send(void *self, void *edx, int b)
{
    unsigned char cmd[3];
    int done = 0;
    (void)self; (void)edx;
    if (XL_FAILED == 1) return;
    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    if (xl_fw_ok_locked()) {
        cmd[0] = 'x'; cmd[1] = (unsigned char)b; cmd[2] = XL_SEND_TMO;
        queue_locked(cmd, 3);
        g_sOutstanding++;
        g_shadow[0] = (unsigned char)b;
        g_shadow[2] = 0x08;
        if (g_log) fprintf(g_log, "%12s x %02X\n", "", b & 0xFF);
        done = 1;
    }
    LeaveCriticalSection(&g_cs);
    if (done) return;
    lpt_outp(0x378, b & 0xFF);
    lpt_outp(0x37A, 0x00);
    if (!xl_wait_ack(1)) { XL_COMMS_ERROR(XL_APP, NULL); return; }
    lpt_outp(0x37A, 0x08);
    {
        DWORD t0 = GetTickCount();
        while ((xl_bits() | (xl_ack() << 3)) == 0x08)
            if (GetTickCount() - t0 > XL_GIVEUP_MS) { XL_COMMS_ERROR(XL_APP, NULL); return; }
    }
}

/* receive n bytes into g_xlBuf with 'y'. Returns 1 ok, 0 timeout, 2 no start
   marker, -1 = adapter problem / old firmware (caller falls back). */
static int xl_block_cmd(char c, int n, int flags, int minFw);

static int xl_recv_block(int n)
{
    return xl_block_cmd('y', n, XL_CART_VER > 2 ? 1 : 0, 6);
}

/* 'y' or 't' block: n bytes into g_xlBuf + status */
static int xl_block_cmd(char c, int n, int flags, int minFw)
{
    unsigned char cmd[5];
    int have = 0, need = n + 1, sentAbort = 0, st = -1;
    DWORD last;
    LARGE_INTEGER t0, t1;

    EnterCriticalSection(&g_cs);
    start_once();
    send_flush_locked();
    if (!ensure_conn_locked() || g_fwVersion < minFw) { LeaveCriticalSection(&g_cs); return -1; }
    QueryPerformanceCounter(&t0);
    cmd[0] = (unsigned char)c;
    cmd[1] = (unsigned char)(n & 0xFF);
    cmd[2] = (unsigned char)(n >> 8);
    cmd[3] = (unsigned char)flags;
    cmd[4] = 0;                                   /* wait forever, we abort */
    queue_locked(cmd, 5);
    flush_locked();
    last = GetTickCount();
    while (have < need && g_com != INVALID_HANDLE_VALUE) {
        DWORD got = 0;
        if (!ReadFile(g_com, g_xlBuf + have, (DWORD)(need - have), &got, NULL)) { com_close(); break; }
        if (got) { have += (int)got; last = GetTickCount(); continue; }
        if (!sentAbort && GetTickCount() - last > XL_GIVEUP_MS + 60u * (DWORD)g_sOutstanding) {
            unsigned char esc = 0x1B;
            log_text("y/t: cartridge not responding, aborted");
            sentAbort = 1;
            last = GetTickCount();
            if (!com_write(g_com, &esc, 1)) com_close();
        } else if (sentAbort && GetTickCount() - last > 3000) {
            com_close();
        }
    }
    if (have == need) {
        g_sOutstanding = 0;
        st = g_xlBuf[n];
    }
    QueryPerformanceCounter(&t1);
    if (g_log) fprintf(g_log, "%12.3f %c %d bytes -> %s (%.1f ms)\n",
                       (double)(t0.QuadPart - g_t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart,
                       c, n, st == 1 ? "ok" : st == 0 ? "timeout" : st == 2 ? "no marker" : "ERROR",
                       (double)(t1.QuadPart - t0.QuadPart) * 1000.0 / (double)g_qpf.QuadPart);
    if (g_log && st == 1 && n > 4 && n <= 128) {      /* small blocks: dump (cartridge info) */
        int i;
        fprintf(g_log, "#   cart version flag %d:", XL_CART_VER);
        for (i = 0; i < n; i++) fprintf(g_log, "%s%02X", i % 32 ? " " : "\n#   ", g_xlBuf[i]);
        fprintf(g_log, "\n#   ");
        for (i = 0; i < n; i++) fputc(g_xlBuf[i] >= 32 && g_xlBuf[i] < 127 ? g_xlBuf[i] : '.', g_log);
        fputc('\n', g_log);
    }
    LeaveCriticalSection(&g_cs);
    return st < 0 ? 0 : st;    /* adapter lost: treat as timeout */
}

/* register-level receive of one byte; -2 = timeout, -1 = no start marker */
static int xl_recv_reg(void)
{
    int s1, s2, s3;
    if (!xl_wait_ack(1)) return -2;
    s1 = xl_bits(); lpt_outp(0x37A, 0x00);
    if (!(s1 & 4)) return -1;
    if (!xl_wait_ack(0)) return -2;
    s2 = xl_bits(); lpt_outp(0x37A, 0x08);
    if (!xl_wait_ack(1)) return -2;
    s3 = xl_bits(); lpt_outp(0x37A, 0x00);
    if (!xl_wait_ack(0)) return -2;
    lpt_outp(0x37A, 0x08);
    if (XL_CART_VER > 2) {
        DWORD t0 = GetTickCount();
        while ((xl_bits() | (xl_ack() << 3)) == 0x01)
            if (GetTickCount() - t0 > XL_GIVEUP_MS) return -2;
    }
    return ((s1 & 3) << 6) | ((s2 & 7) << 3) | (s3 & 7);
}

static int xl_recv_one(void)
{
    int st = xl_recv_block(1);
    if (st == 1) return g_xlBuf[0];
    if (st == 2) return -1;
    if (st == 0) return -2;
    return xl_recv_reg();
}

static int __fastcall xl_recv1(void *self, void *edx)
{
    int v;
    (void)self; (void)edx;
    if (XL_FAILED == 1) return -1;
    v = xl_recv_one();
    if (v == -2) { XL_COMMS_ERROR(XL_APP, NULL); return -1; }
    return v;
}

static int __fastcall xl_recvn(void *self, void *edx, unsigned n, unsigned char *buf, unsigned *sum)
{
    unsigned i = 0, total = 0;
    (void)self; (void)edx;
    if (XL_FAILED) return 0;
    while (i < n) {
        unsigned k, chunk = n - i > PF_MAX ? PF_MAX : n - i;
        int st = xl_recv_block((int)chunk);
        if (st < 0) {                        /* old firmware: byte by byte */
            int v = xl_recv_reg();
            if (v == -2) { XL_COMMS_ERROR(XL_APP, NULL); return 0; }
            if (v < 0) return 0;
            g_xlBuf[0] = (unsigned char)v;
            chunk = 1;
            st = 1;
        }
        if (st == 0) { XL_COMMS_ERROR(XL_APP, NULL); return 0; }
        if (st == 2) return 0;
        for (k = 0; k < chunk; k++) {
            if (!XL_NO_PROGRESS) XL_PROGRESS(XL_APP, NULL);
            buf[i + k] = g_xlBuf[k];
            total += g_xlBuf[k];
        }
        i += chunk;
    }
    if (sum) *sum = total & 0xFFFF;
    return 1;
}

/* 0x4156c0: VRAM tile for the screen grab. Sends 'W', 0x13, x, y (32 bit,
   MSB first) and reads 0x800 bytes with 0x4157e0, without checking errors
   (a failed byte is stored as 0xFF). Same thing, but as one 'y' block. */
#define XL_TILE_ADDR    0x4156c0
#define XL_TILE_LEN     0x800
static const unsigned char XL_TILE_CODE[8] = { 0x53, 0x56, 0x57, 0x8B, 0xF9, 0xE8, 0x16, 0xD7 };

static void xl_send32(void *self, unsigned v)
{
    xl_send(self, NULL, (int)(v >> 24) & 0xFF);
    xl_send(self, NULL, (int)(v >> 16) & 0xFF);
    xl_send(self, NULL, (int)(v >> 8) & 0xFF);
    xl_send(self, NULL, (int)v & 0xFF);
}

static void __fastcall xl_tile(void *self, void *edx, unsigned x, unsigned y, unsigned char *buf)
{
    int i, st = 0;
    (void)edx;
    xl_send(self, NULL, 0x57);
    xl_send(self, NULL, 0x13);
    xl_send32(self, x);
    xl_send32(self, y);
    if (XL_FAILED != 1) {
        st = xl_recv_block(XL_TILE_LEN);
        if (st < 0) {                                /* old firmware */
            for (i = 0; i < XL_TILE_LEN; i++) {
                XL_PROGRESS(XL_APP, NULL);
                buf[i] = (unsigned char)xl_recv1(self, NULL);
            }
            return;
        }
    }
    for (i = 0; i < XL_TILE_LEN; i++) {
        XL_PROGRESS(XL_APP, NULL);
        buf[i] = st == 1 ? g_xlBuf[i] : 0xFF;
    }
    if (st == 0 && XL_FAILED != 1) XL_COMMS_ERROR(XL_APP, NULL);
}

/* 0x413740: "turbo" memory read (after command 'W','T'): addr32, len32, then
   per byte the PC writes 01h/02h/04h and the cartridge toggles ACK; then a
   16-bit sum exchange and "OK". Returns 0 ok, 1 checksum reply not 'O', -1
   failed. */
#define XL_TURBO_ADDR   0x413740
static const unsigned char XL_TURBO_CODE[8] = { 0xA0, 0x54, 0x21, 0x4A, 0x00, 0x83, 0xEC, 0x24 };

/* register-level fallback for one byte; ack = expected ACK phase (toggles) */
static int xl_turbo_reg_byte(int *ack)
{
    static const int outv[3] = { 1, 2, 4 };
    int k, v = 0, s;
    for (k = 0; k < 3; k++) {
        DWORD t0 = GetTickCount();
        lpt_outp(0x378, outv[k]);
        *ack ^= 1;
        while (xl_ack() != *ack)
            if (GetTickCount() - t0 > XL_GIVEUP_MS || g_com == INVALID_HANDLE_VALUE) return -1;
        s = xl_bits();
        v |= k == 0 ? (s & 3) << 6 : k == 1 ? (s & 7) << 3 : (s & 7);
    }
    return v;
}

static int __fastcall xl_turbo(void *self, void *edx, unsigned addr, unsigned len, unsigned char *buf)
{
    unsigned i = 0, sum = 0;
    int first = 1, regAck = 0, r;
    (void)edx;
    if (XL_FAILED) return -1;
    xl_send32(self, addr);
    xl_send32(self, len);
    if (XL_FAILED) return -1;
    while (i < len) {
        unsigned k, chunk = len - i > PF_MAX ? PF_MAX : len - i;
        int st = xl_block_cmd('t', (int)chunk, first, 7);
        if (st < 0) {                                  /* old firmware */
            if (first) {
                DWORD t0 = GetTickCount();
                lpt_outp(0x378, 0x00);
                while ((xl_bits() | (xl_ack() << 3)) != 4)
                    if (GetTickCount() - t0 > XL_GIVEUP_MS) { XL_COMMS_ERROR(XL_APP, NULL); return -1; }
                lpt_outp(0x378, 0xEC);
                t0 = GetTickCount();
                while ((xl_bits() | (xl_ack() << 3)) == 4)
                    if (GetTickCount() - t0 > XL_GIVEUP_MS) { XL_COMMS_ERROR(XL_APP, NULL); return -1; }
            }
            r = xl_turbo_reg_byte(&regAck);
            if (r < 0) { XL_COMMS_ERROR(XL_APP, NULL); return -1; }
            g_xlBuf[0] = (unsigned char)r;
            chunk = 1;
            st = 1;
        }
        first = 0;
        if (st != 1) { XL_COMMS_ERROR(XL_APP, NULL); return -1; }
        for (k = 0; k < chunk; k++) {
            buf[i + k] = g_xlBuf[k];
            sum += g_xlBuf[k];
            if (!XL_NO_PROGRESS) XL_PROGRESS(XL_APP, NULL);
        }
        i += chunk;
        if (XL_FAILED) return -1;
    }
    sum &= 0xFFFF;
    lpt_outp(0x378, 0x01);
    xl_send(self, NULL, (int)(sum >> 8));
    xl_recv1(self, NULL);
    xl_send(self, NULL, (int)(sum & 0xFF));
    xl_recv1(self, NULL);
    lpt_outp(0x378, 0x00);
    r = xl_recv1(self, NULL) & 0xFF;
    if (XL_FAILED) return -1;
    xl_recv1(self, NULL);
    if (XL_FAILED) return -1;
    return r != 0x4F;
}

static void install_xlink_fast_hooks(void)
{
    if (memcmp((void *)XL_SEND_ADDR, XL_SEND_CODE, sizeof(XL_SEND_CODE)) != 0) return;
    if (memcmp((void *)XL_TURBO_ADDR, XL_TURBO_CODE, sizeof(XL_TURBO_CODE)) != 0) return;
    if (memcmp((void *)XL_TILE_ADDR, XL_TILE_CODE, sizeof(XL_TILE_CODE)) != 0) return;
    if (memcmp((void *)XL_RECV1_ADDR, XL_RECV1_CODE, sizeof(XL_RECV1_CODE)) != 0) return;
    if (memcmp((void *)XL_RECVN_ADDR, XL_RECVN_CODE, sizeof(XL_RECVN_CODE)) != 0) return;
    write_jmp((BYTE *)XL_SEND_ADDR, (void *)xl_send);
    write_jmp((BYTE *)XL_RECV1_ADDR, (void *)xl_recv1);
    write_jmp((BYTE *)XL_RECVN_ADDR, (void *)xl_recvn);
    write_jmp((BYTE *)XL_TILE_ADDR, (void *)xl_tile);
    write_jmp((BYTE *)XL_TURBO_ADDR, (void *)xl_turbo);
    g_xlFastHooked = 1;
}

static void install_xlink_hooks(void)
{
    BYTE *base = (BYTE *)GetModuleHandleA(NULL);
    IMAGE_NT_HEADERS *nt;
    if (base != (BYTE *)0x400000) return;
    nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    if (nt->OptionalHeader.SizeOfImage < 0x30000) return;
    if (memcmp((void *)XL_OUTP_ADDR, XL_OUTP_CODE, sizeof(XL_OUTP_CODE)) != 0) return;
    if (memcmp((void *)XL_INP_ADDR, XL_INP_CODE, sizeof(XL_INP_CODE)) != 0) return;
    write_jmp((BYTE *)XL_OUTP_ADDR, (void *)xl_outp);
    write_jmp((BYTE *)XL_INP_ADDR, (void *)xl_inp);
    g_xlinkHooked = 1;
    install_xlink_registry();
    if (g_fast) install_xlink_fast_hooks();
}

/* ------------------------------------------------------------------ */

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(inst);
        InitializeCriticalSection(&g_cs);
        GetModuleFileNameA(inst, g_dir, sizeof(g_dir));
        {
            char *slash = strrchr(g_dir, '\\');
            if (slash) slash[1] = 0;
            _snprintf(g_iniPath, sizeof(g_iniPath), "%sLPTUSB.ini", g_dir);
            g_iniPath[sizeof(g_iniPath) - 1] = 0;
        }
        g_fast = GetPrivateProfileIntA("LPTUSB", "Fast", 1, g_iniPath);
        g_block = GetPrivateProfileIntA("LPTUSB", "Block", 1, g_iniPath);
        hook_rpm();
        if (g_fast) install_fast_hooks();
        install_xlink_hooks();
    } else if (reason == DLL_PROCESS_DETACH) {
        g_stop = 1;
        /* at process exit the other threads have already stopped; do not wait */
        if (g_started) {
            send_flush_locked();
            flush_locked();
            com_close();
            if (g_log) { fclose(g_log); g_log = NULL; }
        }
        (void)reserved;
    }
    return TRUE;
}
