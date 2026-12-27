"""Builds the PHC fixture beside this script and captures pyembroidery 1.5.1's reading of it.

Usage: python3 generate.py

The one public PHC, Embroidermodder's test/Star.phc, is not a readable file: pyembroidery fails on
it with a TypeError and libembroidery reads three stitches. So synthetic.phc is built here from the
layout pyembroidery's PhcReader reads: #PHC0001, the PEC-graphics height at 0x4A and stride at
0x4C, the thread count at 0x4D and one Brother chart index per thread, one blank icon per thread,
the byte at 0x2B added to the 16-bit offset at 0x30 leading to a 16-bit and a 32-bit section length,
ten more bytes, the PEC colour count, that many bytes and 0x1D more, then a PEC stitch block. The
stitches mix short and long moves, a jump, a trim, colour changes and, with two consecutive blocks
in the same thread, the duplicate colour pyembroidery turns into a stop. pyembroidery reads it, and
what it read is saved as synthetic.phc.stitches.txt in the line form of the other embroidery fixtures.
"""
import os
import struct
import sys

import pyembroidery as p

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END", p.COLOR_CHANGE: "COLOR_CHANGE"}


def short(v):
    return bytes([v & 0x7F])


def long(v, flag=0):
    v &= 0xFFF
    return bytes([0x80 | flag | (v >> 8), v & 0xFF])


def stitches():
    s = b""
    s += long(-200, 0x10) + long(150, 0x10)        # jump
    for i in range(12):
        s += short(10) + short(-6 if i % 2 else 6)  # zigzag
    s += long(300) + short(5)                      # long stitch
    s += b"\xfe\xb0\x01"                           # colour change
    s += long(-40, 0x20) + long(-80, 0x20)         # trim, then the move
    for i in range(8):
        s += short(-7) + short(4)
    s += b"\xfe\xb0\x02"                           # colour change to the same thread: a stop
    for i in range(5):
        s += short(3) + short(9)
    s += b"\xfe\xb0\x03"
    s += short(20) + short(20) + short(-20) + short(0)
    return s + b"\xff\x00"


def main():
    threads = [5, 13, 13, 29]
    height, stride = 4, 6
    head = bytearray(0x4F)
    head[0:8] = b"#PHC0001"
    head[0x4A] = height
    head[0x4C] = stride
    head[0x4D:0x4F] = struct.pack("<H", len(threads))
    body = bytes(head) + bytes(threads) + bytes(height * stride * len(threads))
    pec_add = 0x20
    pec_offset = len(body) + 16 - pec_add
    head[0x2B] = pec_add
    head[0x30:0x32] = struct.pack("<H", pec_offset)
    body = bytes(head) + bytes(threads) + bytes(height * stride * len(threads))
    body += bytes(pec_offset + pec_add - len(body))
    body += struct.pack("<H", 6) + bytes(6)        # primary bounds section
    body += struct.pack("<I", 8) + bytes(8)        # sectional bounds section
    body += bytes(10)
    body += bytes([len(threads) - 1]) + bytes(len(threads) - 1) + bytes(0x1D)
    body += stitches()
    path = os.path.join(HERE, "synthetic.phc")
    with open(path, "wb") as out:
        out.write(body)
    pattern = p.read(path)
    with open(path + ".stitches.txt", "w", newline="\n") as out:
        for x, y, c in pattern.stitches:
            out.write("%d,%d,%s\n" % (x, y, NAMES[c & p.COMMAND_MASK]))
        for thread in pattern.threadlist:
            out.write("THREAD %s,%s,%s\n" % (thread.hex_color(), thread.description or "", thread.catalog_number or ""))
    print("synthetic.phc", len(pattern.stitches), "entries", len(pattern.threadlist), "threads")


if __name__ == "__main__":
    sys.exit(main())
