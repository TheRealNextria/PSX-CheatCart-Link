"""
patch_exe.py - makes an old Win9x exe load the LPTUSB adapter DLL.

Usage:
    python patch_exe.py "GSPro Modded.exe" "GSPro USB.exe"
    python patch_exe.py "Xlink95.exe" "Xlink95 USB.exe"

The original is left unchanged; a new exe is created.
Only the name of one import DLL is changed (always the same length):

  GSPro:      "MSVCRT.dll" -> "LPTUSB.dll". LPTUSB.dll forwards all functions
              to the real msvcrt, except _inp/_outp, which go to the adapter.
  X-Link 95:  "WINMM.dll"  -> "XLUSB.dll". XLUSB.dll forwards PlaySoundA to
              winmm and patches the exe's built-in _inp/_outp.
"""
import struct
import sys

# import to rename -> new name (same length); the first one found is used
RENAMES = [("MSVCRT.DLL", b"LPTUSB.dll"), ("WINMM.DLL", b"XLUSB.dll")]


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
    names = []
    o = rva2off(imp_rva)
    while True:
        name_rva = struct.unpack_from("<I", d, o + 12)[0]
        if name_rva == 0:
            break
        no = rva2off(name_rva)
        names.append(d[no:d.index(b"\0", no)].decode("ascii", "replace").upper())
        o += 20
    for OLD, NEW in RENAMES:
        if OLD in names:
            break
    else:
        print("No import of MSVCRT.dll or WINMM.dll found. Is it already patched?")
        return 1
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
        print("Import not found.")
        return 1

    open(dst, "wb").write(d)
    print("Written:", dst)
    print("Put %s and LPTUSB.ini in the same folder as this exe." % NEW.decode())
    return 0


if __name__ == "__main__":
    sys.exit(main())
