"""
classify_sites.py - classifies all calls to GSPro's byte function 0x40b00f.

Usage:  python classify_sites.py gspro.asm
(gspro.asm = objdump -d -M intel of "GSPro Modded.exe")

A call is "SEND" if the reply (eax) is provably not used: after "add esp,4",
eax is overwritten first or a new call follows, before anything reads eax.
For a conditional jump this must hold on both paths. When in doubt (ret,
unknown, too deep) it counts as "DIALOG".
"""
import re
import sys

REG_EAX = re.compile(r"\b(eax|ax|al|ah)\b")


def load(path):
    addr, ins = [], []
    for line in open(path):
        m = re.match(r"\s+([0-9a-f]+):\t[0-9a-f ]+\t(.*)", line)
        if m:
            addr.append(int(m.group(1), 16))
            ins.append(re.sub(r"\s+", " ", m.group(2).strip()))
    return addr, ins


def eax_dead_after(addr, ins, idx_of, start, depth=0):
    """True if eax is guaranteed to be overwritten from instruction 'start'
    before it is read."""
    i = start
    for _ in range(40):
        if i >= len(ins):
            return False
        s = ins[i]
        op = s.split(" ")[0]
        if op == "jmp":
            m = re.match(r"jmp 0x([0-9a-f]+)$", s)
            if not m or depth > 6:
                return False
            t = int(m.group(1), 16)
            if t not in idx_of:
                return False
            return eax_dead_after(addr, ins, idx_of, idx_of[t], depth + 1)
        if op.startswith("ret"):
            return False                      # return: eax is the return value
        if op.startswith("j"):
            # conditional jump: eax must be dead on BOTH paths
            m = re.match(r"j\w+ 0x([0-9a-f]+)$", s)
            if not m or depth > 6:
                return False
            t = int(m.group(1), 16)
            if t not in idx_of:
                return False
            return (eax_dead_after(addr, ins, idx_of, idx_of[t], depth + 1) and
                    eax_dead_after(addr, ins, idx_of, i + 1, depth + 1))
        if op == "call":
            return True                       # call overwrites eax
        if op in ("mov", "lea", "movzx", "movsx"):
            dst, _, src = s[len(op) + 1:].partition(",")
            if REG_EAX.search(src):
                return False                  # reads eax
            if re.fullmatch(r"eax", dst.strip()):
                return True                   # writes all of eax
            if REG_EAX.search(dst):
                return False                  # al/ax partially: doubt
            i += 1
            continue
        if s in ("xor eax,eax", "sub eax,eax"):
            return True
        if REG_EAX.search(s):
            return False                      # any other instruction using eax
        i += 1
    return False


def main():
    addr, ins = load(sys.argv[1])
    idx_of = {a: i for i, a in enumerate(addr)}
    rows = []
    for i, s in enumerate(ins):
        if s != "call 0x40b00f":
            continue
        ret = addr[i + 1]
        arg = ins[i - 1]
        nxt = i + 1
        if ins[nxt] == "add esp,0x4":
            nxt += 1
        kind = "SEND" if eax_dead_after(addr, ins, idx_of, nxt) else "DIALOG"
        rows.append((ret, kind, arg))
    for ret, kind, arg in rows:
        print("%06x %-9s %s" % (ret, kind, arg))
    print()
    print("total %d, send %d, dialog %d" % (
        len(rows), sum(r[1] == "SEND" for r in rows), sum(r[1] == "DIALOG" for r in rows)))


if __name__ == "__main__":
    main()
