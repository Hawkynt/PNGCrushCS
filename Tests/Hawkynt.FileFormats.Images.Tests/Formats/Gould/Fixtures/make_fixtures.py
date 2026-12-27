"""Lays out Gould scanner files by hand from gouldtoppm.c's reading of the header; no Gould writer exists.

  python3 make_fixtures.py <folder>
"""
import struct
import sys

out = sys.argv[1] if len(sys.argv) > 1 else "."


def gould(lines_old, bpl_old, bpp, records, lines_new, bpl_new, nb=0, lead=b"\0\0"):
    block = bytearray(512)
    block[0:2] = lead
    struct.pack_into("<HHHH", block, 2, lines_old, bpl_old, bpp, records)
    struct.pack_into("<III", block, 12, lines_new, bpl_new, nb)
    return bytes(block) + bytes((0x5A ^ i) & 0xFF for i in range(512 * (records - 1)))


def samples(count, step, offset=0):
    return bytes((i * step + offset) & 0xFF for i in range(count))


def save(name, data):
    with open(f"{out}/{name}", "wb") as f:
        f.write(data)


save("short-fields.gould", gould(5, 7, 8, 1, 0, 0) + samples(35, 7))
save("long-fields.gould", gould(0, 0, 8, 1, 300, 2, nb=3) + samples(600, 13))
save("two-records.gould", gould(4, 9, 8, 2, 0, 0) + samples(36, 29, 5))
save("both-fields.gould", gould(3, 5, 8, 1, 99, 99, lead=b"GD") + samples(15, 31))
save("one-pixel.gould", gould(1, 1, 8, 1, 0, 0) + b"\x80")
# Valid for the header, but gouldtoppm refuses: colour type bits/8 is 0.
save("four-bits.gould", gould(5, 4, 4, 1, 0, 0) + samples(20, 3))
