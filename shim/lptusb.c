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
    (void)p;
    while (!g_stop) {
        Sleep(2);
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

/* replace ReadProcessMemory in the exe's import table */
static void hook_rpm(void)
{
    BYTE *base = (BYTE *)GetModuleHandleA(NULL);
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    IMAGE_NT_HEADERS *nt;
    IMAGE_IMPORT_DESCRIPTOR *imp;
    DWORD rva;

    g_realRPM = (RPM_FN)GetProcAddress(GetModuleHandleA("kernel32.dll"), "ReadProcessMemory");
    if (!base || dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    rva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (!rva) return;
    for (imp = (IMAGE_IMPORT_DESCRIPTOR *)(base + rva); imp->Name; imp++) {
        IMAGE_THUNK_DATA *names, *iat;
        if (_stricmp((char *)(base + imp->Name), "KERNEL32.dll") != 0) continue;
        if (!imp->OriginalFirstThunk) continue;
        names = (IMAGE_THUNK_DATA *)(base + imp->OriginalFirstThunk);
        iat = (IMAGE_THUNK_DATA *)(base + imp->FirstThunk);
        for (; names->u1.AddressOfData; names++, iat++) {
            IMAGE_IMPORT_BY_NAME *ibn;
            DWORD old;
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            ibn = (IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData);
            if (strcmp((char *)ibn->Name, "ReadProcessMemory") != 0) continue;
            if (VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), PAGE_READWRITE, &old)) {
                iat->u1.Function = (ULONG_PTR)fake_RPM;
                VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), old, &old);
                g_rpmHooked = 1;
            }
            return;
        }
    }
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
