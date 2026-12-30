"""Makes the image hoses GIMP itself no longer writes. Run with: python -I make_fixtures.py <folder>"""
import struct
import sys
from pathlib import Path

target = Path(sys.argv[1])


def brush(width, height, depth, pixels, name="cell", version=2, spacing=30):
    text = name.encode("utf-8") + b"\0" if name is not None else b""
    if version == 1:
        return struct.pack(">5I", 20 + len(text), 1, width, height, depth) + text + pixels
    return struct.pack(">5I4sI", 28 + len(text), version, width, height, depth, b"GIMP", spacing) + text + pixels


def pattern(width, height, pixels, name="colours"):
    text = name.encode("utf-8") + b"\0"
    return struct.pack(">5I4s", 24 + len(text), 1, width, height, 3, b"GPAT") + text + pixels


def ramp(count, step=7, start=3):
    return bytes((start + i * step) & 255 for i in range(count))


def half(values):
    """CinePaint's 16-bit numbers: the upper half of a 32-bit float."""
    return b"".join(struct.pack(">f", v)[:2] for v in values)


def write(name, title, parameters, cells):
    second = str(len(cells)) + (" " + parameters if parameters else "")
    (target / name).write_bytes(title.encode("utf-8") + b"\n" + second.encode("ascii") + b"\n" + b"".join(cells))


# The form before parameters: a mask with a pattern of the same size behind it, then a mask alone.
write("mask-and-pattern.gih", "Old hose", "", [
    brush(5, 3, 1, ramp(15, 17), "first", spacing=10) + pattern(5, 3, ramp(45, 5)),
    brush(2, 4, 1, ramp(8, 31), "second", spacing=10) + pattern(2, 4, ramp(24, 11), "other colours"),
])
# Version 1 has no magic number and no spacing.
write("version-1.gih", "Version one", "ncells:3 cellwidth:7 cellheight:2 step:100 dim:1 cols:1 rows:1 placement:constant rank0:3 sel0:incremental", [
    brush(7, 2, 1, ramp(14, 18), "one", version=1),
    brush(1, 1, 1, b"\x40", None, version=1),
    brush(3, 5, 1, ramp(15, 9), "three", version=1),
])
# CinePaint: 16-bit numbers, marked by version 3 and depth 18, or by depth 2 in version 2.
levels = [0.0, 0.25, 0.5, 0.75, 1.0, 0.125, 0.0625, 0.9]
write("cinepaint.gih", "CinePaint", "ncells:2 cellwidth:4 cellheight:2 step:100 dim:1 cols:1 rows:1 placement:constant rank0:2 sel0:random", [
    brush(4, 2, 18, half(levels), "deep", version=3),
    brush(2, 4, 2, half(levels[::-1]), "deep too", version=2),
])
# Several dimensions, colours, cells of unlike sizes, a name beyond ASCII and one of no letters.
write("three-dimensions.gih", "Größe \u2192 drei", "ncells:4 cellwidth:6 cellheight:6 step:75 dim:3 cols:2 rows:2 placement:random rank0:2 sel0:pressure rank1:1 sel1:ytilt rank2:2 sel2:velocity", [
    brush(3, 3, 4, ramp(36, 7), "ä", spacing=55),
    brush(1, 6, 4, ramp(24, 21), "", spacing=1),
    brush(6, 1, 4, ramp(24, 33), "third", spacing=1000),
    brush(1, 1, 4, b"\xff\x80\x00\x00", "clear", spacing=55),
])
