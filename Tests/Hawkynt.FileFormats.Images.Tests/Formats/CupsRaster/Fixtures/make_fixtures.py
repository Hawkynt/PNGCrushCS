#!/usr/bin/env python3
"""Lays out one page for every colour space, depth and colour order, as version 3 of CUPS raster.

Usage: make_fixtures.py OUT.ras   (little-endian, as Ghostscript writes on a PC)

The samples are drawn at random with runs in them, the same for the banded and the planar page of a kind,
so that a reader of banded pages can say what the planar one looks like.
"""
import random, struct, sys

NAMES = {0: 1, 1: 3, 2: 4, 3: 1, 4: 3, 5: 3, 6: 4, 7: 4, 8: 4, 9: 4, 10: 4, 11: 4, 12: 1, 13: 1, 14: 1,
         15: 3, 16: 3, 17: 4, 18: 1, 19: 3, 20: 3, 32: 3, 35: 3, 46: 3, **{48 + n: n + 1 for n in range(15)}}
WIDTH, HEIGHT = 11, 4
rng = random.Random(886)


def samples(colors, bits):
    """HEIGHT rows of WIDTH pixels of colors samples; some pixels and lines repeat the one before."""
    rows = []
    for y in range(HEIGHT):
        if y and rng.random() < 0.3:
            rows.append(rows[-1])
            continue
        row = []
        for x in range(WIDTH):
            row.append(row[-1] if x and rng.random() < 0.4 else [rng.choice((0, (1 << bits) - 1, rng.getrandbits(bits))) for _ in range(colors)])
        rows.append(row)
    return rows


def pack(values, bits):
    if bits == 16:
        return struct.pack("<%dH" % len(values), *values)
    text = "".join(format(v, "0%db" % bits) for v in values)
    text += "0" * (-len(text) % 8)
    return bytes(int(text[i:i + 8], 2) for i in range(0, len(text), 8))


def page(space, bits, order, colors, rows):
    slots = 4 if colors == 3 and bits < 8 else 8 if colors == 6 and bits == 1 else colors
    if order == 0:
        body = [pack([v for p in row for v in [0] * (slots - colors) + p], bits) for row in rows]
        pixel = slots * bits
    elif order == 1:
        body = [b"".join(pack([p[c] for p in row], bits) for c in range(colors)) for row in rows]
        pixel = bits
    else:
        body = [pack([p[c] for p in row], bits) for c in range(colors) for row in rows]
        pixel = bits
    head = bytearray(1796)
    head[0:5] = b"synth"
    struct.pack_into("<2I", head, 276, 300, 600)
    struct.pack_into("<2I", head, 372, WIDTH, HEIGHT)
    struct.pack_into("<5I", head, 384, bits, pixel, len(body[0]), order, space)
    struct.pack_into("<I", head, 420, colors)
    return bytes(head) + b"".join(body)


with open(sys.argv[1], "wb") as out:
    out.write(b"3SaR")
    for space, colors in NAMES.items():
        for bits in (1, 2, 4, 8, 16):
            n = 6 if space == 9 and bits == 1 else colors
            if bits < 8 and (n > 4 and space != 9 or space in (15, 16) or 32 <= space < 48):
                continue
            rows = samples(n, bits)
            for order in ((0,) if space in (15, 16) or 32 <= space < 48 else (0, 1, 2)):
                out.write(page(space, bits, order, n, rows))
