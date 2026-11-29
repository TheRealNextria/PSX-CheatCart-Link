"""
patch_exe.py - makes an old Win9x exe use LPTUSB.dll instead of MSVCRT.dll.

Usage:
    python patch_exe.py "GSPro Modded.exe" "GSPro USB.exe"

The original is left unchanged; a new exe is created.
Only the name of the import DLL is changed ("MSVCRT.dll" -> "LPTUSB.dll",
exactly the same length). LPTUSB.dll forwards all functions to the real
msvcrt, except _inp/_outp, which go to the USB adapter.
"""
import struct
import sys

OLD = "MSVCRT.DLL"
NEW = b"LPTUSB.dll"


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 1
    src, dst = sys.argv[1], sys.argv[2]
    d = bytearray(open(src, "rb").read())

    pe = struct.unpack_from("<I", d, 0x3C)[0]
    if d[pe:pe + 4] != b"PE\0\0":
        print("Not a valid Windows exe.")
        return 1
    nsec = struct.unpack_from("<H", d, pe + 6)[0]
    optsz = struct.unpack_from("<H", d, pe + 20)[0]
    opt = pe + 24
    if struct.unpack_from("<H", d, opt)[0] != 0x10B:
        print("Only 32-bit exes are supported.")
        return 1

    secs = []
    for i in range(nsec):
        o = opt + optsz + i * 40
        vs, va, rs, ra = struct.unpack_from("<IIII", d, o + 8)
        secs.append((va, max(vs, rs), ra))

    def rva2off(rva):
        for va, size, ra in secs:
            if va <= rva < va + size:
                return rva - va + ra
        raise ValueError("RVA outside sections: %x" % rva)

    imp_dir = opt + 96 + 1 * 8          # data directory 1 = import table
    bound_dir = opt + 96 + 11 * 8       # data directory 11 = bound imports
    imp_rva = struct.unpack_from("<I", d, imp_dir)[0]
    o = rva2off(imp_rva)
    found = False
    while True:
        oft, ts, fc, name_rva, ft = struct.unpack_from("<IIIII", d, o)
        if name_rva == 0:
            break
        no = rva2off(name_rva)
        name = d[no:d.index(b"\0", no)].decode("ascii", "replace")
        if name.upper() == OLD:
            if len(name) != len(NEW):
                print("Unexpected name length:", name)
                return 1
            d[no:no + len(NEW)] = NEW
            if ts != 0:
                # bound import: invalidate the binding so Windows resolves it again
                if oft == 0:
                    print("Bound import without OriginalFirstThunk; cannot patch safely.")
                    return 1
                struct.pack_into("<II", d, o + 4, 0, 0)
                struct.pack_into("<II", d, bound_dir, 0, 0)
                print("Note: import binding removed.")
            found = True
            print("Import %s -> %s (offset 0x%X)" % (name, NEW.decode(), no))
        o += 20

    if not found:
        print("No import of MSVCRT.dll found. Is it already patched?")
        return 1

    open(dst, "wb").write(d)
    print("Written:", dst)
    print("Put LPTUSB.dll and LPTUSB.ini in the same folder as this exe.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
