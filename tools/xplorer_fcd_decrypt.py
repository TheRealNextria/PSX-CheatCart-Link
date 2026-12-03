#!/usr/bin/env python3
"""Decrypt a Blaze Xplorer .FCD ROM image (algo from psx-spx)."""
import sys

def decrypt(rom: bytes) -> bytes:
    out = bytearray(len(rom))
    for i, b in enumerate(rom):
        x = 0x45
        y = (i & 0x37) ^ 0x2C
        if i & 0x001: x ^= 0x01
        if i & 0x002: x ^= 0x01
        if i & 0x004: x ^= 0x06
        if i & 0x008: x ^= 0x04
        if i & 0x010: x ^= 0x18
        if i & 0x020: x ^= 0x30
        if i & 0x040: x ^= 0x60
        if i & 0x080: x ^= 0x40
        if i & 0x100: x ^= 0x80
        if (i & 0x006) == 0x006: x ^= 0x0C
        if (i & 0x00E) == 0x00E: x ^= 0x08
        if (i & 0x01F) >= 0x016: x -= 0x10
        out[i] = ((b ^ (x & 0xFF)) + y) & 0xFF
    return bytes(out)

if __name__ == "__main__":
    src = sys.argv[1]
    dst = sys.argv[2] if len(sys.argv) > 2 else src.rsplit(".", 1)[0] + ".bin"
    open(dst, "wb").write(decrypt(open(src, "rb").read()))
    print("wrote", dst)
