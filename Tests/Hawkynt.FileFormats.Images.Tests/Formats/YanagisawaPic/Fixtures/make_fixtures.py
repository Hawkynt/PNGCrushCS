#!/usr/bin/env python3
"""Writes made-up PIC files of every kind from the description of the format, on its own and not with the package's writer.

make_fixtures.py <folder>
"""
import sys

class Bits:
    def __init__(self): self.text = ""
    def put(self, value, count): self.text += format(value, "0%db" % count) if count else ""
    def length(self, n):
        count = (n + 1).bit_length() - 1
        self.text += "1" * (count - 1) + "0"
        self.put(n + 1 - (1 << count), count)
    def bytes(self):
        text = self.text + "0" * (-len(self.text) % 8)
        return bytes(int(text[i:i + 8], 2) for i in range(0, len(text), 8))

def picture(w, h, colours):
    """Discs, a slanted stripe and a chequered corner, as numbers below `colours`."""
    rows = [[0] * w for _ in range(h)]
    for k in range(1, 9):
        cx, cy, r = k * 37 % w, k * 23 % h, 3 + k * 5 % 17
        for y in range(h):
            for x in range(w):
                if (x - cx) ** 2 + (y - cy) ** 2 < r * r: rows[y][x] = k * 7 % colours
    for y in range(h):
        x = (y * 2 + 3) % w
        rows[y][x] = 5 % colours
    for y in range(min(h, 9)):
        for x in range(min(w, 9)): rows[y][x] = (x + y) % 2 * 3 % colours
    return [c for row in rows for c in row]

def compress(w, codes, depth, cached):
    bits, h = Bits(), len(codes) // w
    change = [i == 0 or codes[i] != codes[i - 1] for i in range(len(codes))]
    recent, places = [None] * 128, list(range(127, -1, -1))  # places, the oldest last
    places = places[-1:] + places[:-1]                       # place 0 counts as the newest at first
    at = -1
    while True:
        after = next((i for i in range(at + 1, len(codes)) if change[i]), len(codes))
        bits.length(after - at)
        if after == len(codes): return bits.bytes()
        at, code = after, codes[after]
        if not cached: bits.put(code, depth)
        elif code in recent:
            place = recent.index(code)
            bits.put(1, 1); bits.put(place, 7)
            places.remove(place); places.insert(0, place)
        else:
            place = places.pop(); places.insert(0, place); recent[place] = code
            bits.put(0, 1); bits.put(code, depth)
        y, x = divmod(at, w)
        chain = ""
        while y + 1 < h:
            y += 1
            for step, text in ((0, "10"), (-1, "01"), (1, "11"), (-2, "0010"), (2, "0011")):
                if 0 <= x + step < w and change[y * w + x + step] and codes[y * w + x + step] == code: break
            else: break
            x += step; change[y * w + x] = False; chain += text
        bits.text += "1" + chain + "000" if chain else "0"

def pic(model, mode, depth, w, h, codes, extra=b"", comment=b"", dummy=b"", stored=None):
    word = lambda n: n.to_bytes(2, "big")
    cached = depth > 8 and model != 3
    return (b"PIC" + comment + b"\x1a" + dummy + b"\0\0" + bytes([mode << 4 | model]) + word(depth) + word(w) + word(h)
            + extra + compress(w, codes, depth, cached))

def spread(number, bits): return (number * 40503 + number * number * 977) & ((1 << bits) - 1)

def palette(count, bits):
    out = Bits()
    for i in range(count): out.put(spread(i, bits), bits)
    return out.bytes()

target = sys.argv[1] + "/"
def write(name, data): open(target + name + ".pic", "wb").write(data)
def direct(w, h, bits): return [spread(c, bits) for c in picture(w, h, 200)]
W, H = 61, 43
SQUARE = b"\xff\xff\xff\xff\x01\x01"
write("x68000-4", pic(0, 0, 4, W, H, picture(W, H, 16), palette(16, 16)))
write("x68000-8", pic(0, 0, 8, W, H, picture(W, H, 200), palette(256, 16)))
write("x68000-15", pic(0, 0, 15, W, H, direct(W, H, 15), comment="絵".encode("cp932"), dummy=b"+0001"))
write("x68000-16", pic(0, 0, 16, W, H, direct(W, H, 16)))
write("msx-15", pic(0, 0, 15, 256, 212, direct(256, 212, 15), comment=b"/MM/MSB/:made up"))
write("pc88va-8", pic(1, 0, 8, 320, 200, direct(320, 200, 8)))
write("pc88va-12", pic(1, 1, 12, 320, 200, direct(320, 200, 12)))
write("pc88va-16", pic(1, 1, 16, 320, 200, direct(320, 200, 16)))
write("pc88va-pairs", pic(1, 2, 16, 320, 200, direct(320, 200, 16)))
write("fmtowns-0", pic(2, 0, 15, W, H, direct(W, H, 15), SQUARE))
write("fmtowns-5", pic(2, 5, 15, W, H, direct(W, H, 15)))
write("fmtowns-12", pic(2, 12, 15, W, H, direct(W, H, 15)))
write("macintosh-15", pic(3, 0, 15, W, H, direct(W, H, 15)))
write("generic-4", pic(15, 0, 4, W, H, picture(W, H, 16), SQUARE + b"\x05" + palette(16, 15)))
write("generic-8", pic(15, 15, 8, W, H, picture(W, H, 200), b"\x00\x10\x00\x20\x0d\x09\x08" + palette(256, 24)))
write("generic-12", pic(15, 0, 12, W, H, direct(W, H, 12), SQUARE))
write("generic-15", pic(15, 0, 15, W, H, direct(W, H, 15), SQUARE))
write("generic-1-15", pic(15, 1, 15, W, H, direct(W, H, 15), b"\xff\xff\xff\xff\x00\x00"))
write("generic-16", pic(15, 0, 16, W, H, direct(W, H, 16), SQUARE))
write("generic-24", pic(15, 0, 24, W, H, direct(W, H, 24), SQUARE))
