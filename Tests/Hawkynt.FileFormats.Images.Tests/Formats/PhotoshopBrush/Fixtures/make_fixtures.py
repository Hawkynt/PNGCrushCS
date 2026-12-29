"""Makes the forms of Photoshop brush files that no small free sample has. Usage: make_fixtures.py <folder>"""
import struct
import sys
from pathlib import Path

folder = Path(sys.argv[1])


def pack(row):
    """PackBits as Photoshop does it: two of a kind make a run, but only three end a row of others."""
    out, i = b"", 0
    while i < len(row):
        n = 1
        while i + n < len(row) and n < 128 and row[i + n] == row[i]:
            n += 1
        if n > 1:
            out += bytes((257 - n, row[i]))
            i += n
            continue
        start = i
        i += 1
        while i < len(row) and i - start < 128 and not (i + 2 < len(row) and row[i] == row[i + 1] == row[i + 2]):
            i += 1
        out += bytes((i - start - 1,)) + row[start:i]
    return out


def tip(top, left, height, width, depth, packed, data):
    """Bounds, depth, compression and samples, as all versions have them."""
    stride = len(data) // height
    if packed:
        rows = [pack(data[y * stride:(y + 1) * stride]) for y in range(height)]
        data = struct.pack(f">{height}H", *map(len, rows)) + b"".join(rows)
    return struct.pack(">4iHB", top, left, top + height, left + width, depth, packed) + data


def ramp(count, step=7, start=0):
    return bytes((start + i * step) & 255 for i in range(count))


def blob(width, height):
    return bytes(255 if 1 < x < width - 2 and 0 < y < height - 1 else (x * y) & 255 for y in range(height) for x in range(width))


def words(values):
    return struct.pack(f">{len(values)}H", *values)


def sampled(version, name, spacing, top, left, height, width, depth, packed, data):
    text = (name + "\0").encode("utf-16-be") if version == 2 else b""
    body = struct.pack(">IH", 0, spacing) + (struct.pack(">I", len(text) // 2) + text if version == 2 else b"")
    body += struct.pack(">B4h", 1, top, left, top + height, left + width) + tip(top, left, height, width, depth, packed, data)
    return struct.pack(">HI", 2, len(body)) + body


def computed(spacing, diameter, roundness, angle, hardness):
    return struct.pack(">HIIHHHhH", 1, 14, 0, spacing, diameter, roundness, angle, hardness)


def legacy(name, version, *brushes):
    (folder / name).write_bytes(struct.pack(">2H", version, len(brushes)) + b"".join(brushes))


def section(key, data):
    return b"8BIM" + key + struct.pack(">I", len(data)) + data + bytes(-len(data) % 4)


def modern(name, version, sub, *tips):
    samples = b""
    for i, (top, left, height, width, depth, packed, data) in enumerate(tips):
        body = tip(top, left, height, width, depth, packed, data)
        identifier = b"%08x-0000-1000-8000-000000000000" % (i + 1)
        entry = bytes((len(identifier),)) + identifier
        if sub == 1:
            entry += struct.pack(">4hH", top, left, top + height, left + width, depth) + body
        else:
            # A virtual memory array list of 56 channels with two masks, of which only the last channel is there.
            inner = struct.pack(">I", depth) + body
            entry += struct.pack(">HHI", 1, 0, 3)
            array = struct.pack(">4iI", top, left, top + height, left + width, 56) + bytes(55 * 4)
            array += struct.pack(">II", 1, len(inner)) + inner + bytes(8)
            entry += struct.pack(">I", len(array)) + array
        samples += struct.pack(">I", len(entry)) + entry + bytes(-len(entry) % 4)
    (folder / name).write_bytes(struct.pack(">2H", version, sub) + section(b"samp", samples) + section(b"patt", b"") + section(b"tEst", b"kept"))


legacy("version-1.abr", 1,
       sampled(1, "", 25, 3, 4, 7, 5, 8, 0, ramp(35)),
       computed(25, 13, 60, -30, 80),
       sampled(1, "", 130, 0, 0, 9, 20, 8, 1, blob(20, 9)))
legacy("version-2.abr", 2,
       computed(1, 100, 100, 0, 0),
       sampled(2, "Größe → drei", 1, -2, -3, 4, 6, 8, 0, ramp(24, 11, 3)),
       sampled(2, "", 999, 0, 0, 1, 300, 8, 1, bytes(100) + ramp(100, 3) + b"\xff" * 100))
legacy("one-bit.abr", 2, sampled(2, "bits", 25, 0, 0, 3, 11, 1, 0, bytes.fromhex("ffe0a1408020")), sampled(2, "packed bits", 25, 0, 0, 2, 40, 1, 1, bytes.fromhex("ffffffffff0000000001")))
modern("version-6-1.abr", 6, 1, (1, 2, 6, 5, 8, 0, ramp(30, 9)), (0, 0, 8, 30, 8, 1, blob(30, 8)))
modern("version-7.abr", 7, 2, (0, 0, 3, 3, 8, 0, ramp(9, 28)))
modern("version-9.abr", 9, 2, (-5, -6, 3, 4, 8, 0, ramp(12, 21)))
modern("version-10.abr", 10, 2, (1, 2, 6, 5, 8, 0, ramp(30, 8)), (0, 0, 8, 30, 8, 1, blob(30, 8)))
modern("sixteen-bit.abr", 6, 2,
       (0, 0, 3, 5, 16, 0, words([i * 2340 for i in range(14)] + [32768])),
       (0, 0, 3, 5, 16, 0, words([i * 4681 for i in range(14)] + [65535])))
modern("sixteen-bit-packed.abr", 6, 1, (0, 0, 2, 40, 16, 1, words([32768] * 30 + [i * 1000 for i in range(20)] + [0] * 30)))
