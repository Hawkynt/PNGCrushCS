"""Writes MetaMorph stacks byte by byte from the layout tifffile reads (tifffile.py: read_uic1tag ... read_uic4tag).

Run with any Python 3 in this folder: python3 make_fixtures.py. Only the standard library is used, so the files do
not depend on this package's writer.
"""
import struct
from pathlib import Path

HERE = Path(__file__).parent


class Stk:
    """A little-endian TIFF of one directory, its blocks placed after the directory in the order they are added."""

    def __init__(self, entries_count):
        self.body = bytearray()
        self.start = 8 + 2 + entries_count * 12 + 4

    def place(self, block, align=2):
        while len(self.body) % align:
            self.body.append(0)
        at = self.start + len(self.body)
        self.body += block
        return at


def text(value):
    data = value.encode("latin-1") + b"\0"
    return struct.pack("<I", len(data)) + data


def write(name, width, height, samples, bits, sample_format, planes_data, uic1, uic2, uic3=None, uic4=None,
          descriptions=None, rows_per_strip=None, list_every_plane=False):
    planes = len(planes_data)
    rows_per_strip = rows_per_strip or height
    strips = (height + rows_per_strip - 1) // rows_per_strip
    row_bytes = width * samples * bits // 8
    tags = [256, 257, 258, 259, 262] + ([270] if descriptions else []) + [273, 277, 278, 279]
    tags += [339] if sample_format != 1 else []
    tags += [33628] + ([33629] if uic2 is not None else []) + ([33630] if uic3 is not None else []) + ([33631] if uic4 is not None else [])
    stk = Stk(len(tags))
    fields = {}

    def field(tag, kind, count, value):
        fields[tag] = (kind, count, value)

    field(256, 4, 1, struct.pack("<I", width))
    field(257, 4, 1, struct.pack("<I", height))
    bits_block = struct.pack(f"<{samples}H", *([bits] * samples))
    field(258, 3, samples, bits_block if samples == 1 else struct.pack("<I", stk.place(bits_block)))
    field(259, 3, 1, struct.pack("<H", 1))
    field(262, 3, 1, struct.pack("<H", 2 if samples == 3 else 1))
    if descriptions:
        d = "\0".join(descriptions).encode("latin-1") + b"\0"
        field(270, 2, len(d), struct.pack("<I", stk.place(d)))
    field(277, 3, 1, struct.pack("<H", samples))
    field(278, 4, 1, struct.pack("<I", rows_per_strip))
    if sample_format != 1:
        field(339, 3, 1, struct.pack("<H", sample_format))

    # UIC1: pairs first, then the values they point at.
    pairs_at = stk.place(bytes(8 * len(uic1)), 4)
    pairs = bytearray()
    for tag_id, value in uic1:
        if isinstance(value, int):
            pairs += struct.pack("<II", tag_id, value)
        else:
            pairs += struct.pack("<II", tag_id, stk.place(value))
    stk.body[pairs_at - stk.start:pairs_at - stk.start + len(pairs)] = pairs
    field(33628, 4, len(uic1), struct.pack("<I", pairs_at))
    if uic2 is not None:
        field(33629, 5, planes, struct.pack("<I", stk.place(b"".join(struct.pack("<6I", *p) for p in uic2))))
    if uic3 is not None:
        field(33630, 5, planes, struct.pack("<I", stk.place(b"".join(struct.pack("<2I", *w) for w in uic3))))
    if uic4 is not None:
        block = b"".join(struct.pack("<H", tag_id) + value for tag_id, value in uic4) + struct.pack("<H", 0)
        field(33631, 4, planes, struct.pack("<I", stk.place(block)))

    pixels_at = stk.place(b"", 16)
    offsets, counts = [], []
    for p in range(planes if list_every_plane else 1):
        for s in range(strips):
            offsets.append(pixels_at + p * row_bytes * height + s * rows_per_strip * row_bytes)
            counts.append(min(rows_per_strip, height - s * rows_per_strip) * row_bytes)
    if len(offsets) == 1:
        field(273, 4, 1, struct.pack("<I", offsets[0]))
        field(279, 4, 1, struct.pack("<I", counts[0]))
    else:
        field(273, 4, len(offsets), struct.pack("<I", stk.place(struct.pack(f"<{len(offsets)}I", *offsets))))
        field(279, 4, len(counts), struct.pack("<I", stk.place(struct.pack(f"<{len(counts)}I", *counts))))
    # The offsets were placed after the pixels' start was taken, so the pixels go after everything.
    pixels_at2 = stk.place(b"", 16)
    shift = pixels_at2 - pixels_at
    if shift:
        offsets = [o + shift for o in offsets]
        if len(offsets) == 1:
            field(273, 4, 1, struct.pack("<I", offsets[0]))
        else:
            at = struct.unpack("<I", fields[273][2])[0] - stk.start
            stk.body[at:at + 4 * len(offsets)] = struct.pack(f"<{len(offsets)}I", *offsets)
    stk.place(b"".join(planes_data), 16)

    header = b"II" + struct.pack("<HI", 42, 8) + struct.pack("<H", len(tags))
    for tag in tags:
        kind, count, value = fields[tag]
        header += struct.pack("<HHI", tag, kind, count) + value.ljust(4, b"\0")
    header += struct.pack("<I", 0)
    assert len(header) == stk.start
    (HERE / name).write_bytes(header + bytes(stk.body))


# A Z series of three 16-bit planes with the tags MetaMorph writes most.
w, h = 7, 5
planes16 = [struct.pack(f"<{w * h}H", *[(p * 20011 + i * 997) % 65536 for i in range(w * h)]) for p in range(3)]
write("zseries16.stk", w, h, 1, 16, 1, planes16,
      uic1=[(0, 1), (3, 1), (4, struct.pack("<II", 13, 100)), (5, struct.pack("<II", 17, 100)), (6, text("um")),
            (7, text("made up stack")), (15, 2), (16, struct.pack("<II", 2451576, 54362783)),
            (28, 12345)],  # passed over in a stack, as tifffile does
      uic2=[(1, 2, 2451576, 54362783 + p * 1000, 2451577, 1000 * p) for p in range(3)],
      uic3=[(488, 1), (561, 1), (640, 1)],
      uic4=[(28, b"".join(struct.pack("<4I", 10 + p, 1, 20 + p, 2) for p in range(3))),
            (37, b"".join(text(f"stage {p}") for p in range(3))),
            (40, b"".join(struct.pack("<2I", 5 * p, 4) for p in range(3))),
            (41, struct.pack("<3I", 1, 1, 0))],
      descriptions=["plane 0", "plane 1", "plane 2"])

# One RGB plane without UIC2, a property and a stage position kept in UIC1.
rgb = bytes((i * 37) % 256 for i in range(4 * 3 * 3))
prop = bytes([5]) + b"Light" + struct.pack("<IB", 0, 2) + bytes([3]) + b"LED"
write("rgb8.stk", 4, 3, 3, 8, 1, [rgb],
      uic1=[(7, text("colour")), (36, prop), (28, struct.pack("<4I", 3, 2, 5, 4))],
      uic2=None)

# A time series of two floating-point planes in strips of one row, every plane's strips listed.
floats = [struct.pack("<6f", *[(p - 0.5) * (i - 2.25) for i in range(6)]) for p in range(2)]
write("timeseries-float.stk", 3, 2, 1, 32, 3, floats,
      uic1=[(6, text("pixel"))],
      uic2=[(0, 1, 2459000, 1000 * p, 2459000, 0) for p in range(2)],
      rows_per_strip=1, list_every_plane=True)

# Two planes of unsigned 32-bit numbers.
ints = [struct.pack("<4I", *[(p * 4 + i) * 1_000_003 for i in range(4)]) for p in range(2)]
write("uint32.stk", 2, 2, 1, 32, 1, ints, uic1=[(0, 0)], uic2=[(0, 1, 2459000, 0, 2459000, 0)] * 2)
