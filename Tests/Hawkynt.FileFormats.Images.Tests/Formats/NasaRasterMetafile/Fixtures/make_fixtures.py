"""Writes raster metafiles opcode by opcode from NASA-TM-102588 (1989), Appendix A, and expected.tsv with the pixels
each channel must hold.

Run with any Python 3 in this folder: python3 make_fixtures.py. Only the standard library is used. No reader or
writer other than the document exists, so these files and the pixels are the document's reading, not an oracle's.
"""
import struct
from pathlib import Path

HERE = Path(__file__).parent
RL, PD, I, COL, SF, LDY, EL, EF, AD, MAP, CON, LDX = 0, 1, 2, 3, 4, 5, 6, 7, 0xA, 0xB, 0xC, 0xD
NOP = 0xFFFF


class Rm:
    def __init__(self, big=False):
        self.words = []
        self.big = big

    def op(self, tag, value=0):
        if value > 0xFFF:
            self.words.append(0xC000 | value >> 12)
        self.words.append(tag << 12 | value & 0xFFF)

    def end_record(self):
        while len(self.words) % 256:
            self.words.append(NOP)

    def header(self, width, height, table, colour, entry_bits, channels, data_bits, background):
        assert len(self.words) % 256 == 0
        values = [width, height, table, colour, entry_bits, channels, data_bits] + background
        values += [0] * (127 - len(values))
        self.words += [0xE000, 0]
        for v in values:
            self.words += [v & 0xFFFF, v >> 16] if not self.big else [v >> 16, v & 0xFFFF]

    def bytes(self):
        self.end_record()
        return struct.pack((">" if self.big else "<") + f"{len(self.words)}H", *self.words)


expected = []


def grey_file(big):
    # 6 x 4, 8-bit grey, background 9: a run, single pixels, background pixels, a short line, a blank line.
    rm = Rm(big)
    rm.header(6, 4, 0, 0, 0, 1, 8, [9])
    rm.op(AD)  # an application record, ignored whole
    rm.words += [0x1234] * 255
    rm.op(SF)
    rm.op(RL, 3); rm.op(I, 200); rm.op(PD, 7); rm.op(LDX, 2); rm.op(EL)
    rm.words.append(NOP)
    rm.op(PD, 1); rm.op(PD, 2); rm.op(EL)  # ends early: background follows
    rm.op(LDY, 1)  # one line of background
    rm.words += [0xC000]; rm.op(RL, 6); rm.op(I, 255); rm.op(EL)  # a run length led by a continuation of 0
    rm.op(EF)
    rm.words += [0x1111] * 3  # ignored after EF
    return rm.bytes(), [200, 200, 200, 7, 9, 9, 1, 2, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 255, 255, 255, 255, 255, 255]


data, pixels = grey_file(False)
(HERE / "grey.rm").write_bytes(data)
expected.append(("grey.rm", 0, 0, pixels))
data, _ = grey_file(True)
(HERE / "grey-bigendian.rm").write_bytes(data)
expected.append(("grey-bigendian.rm", 0, 0, pixels))

# RGB intensity: three channels of 4 x 2, each its own SF ... EF record.
rm = Rm()
rm.header(4, 2, 0, 1, 0, 3, 8, [0, 0, 0])
rgb = [[(c * 80 + i * 20) % 256 for i in range(8)] for c in range(3)]
for c in range(3):
    rm.op(SF)
    for y in range(2):
        for x in range(4):
            rm.op(PD, rgb[c][y * 4 + x])
        rm.op(EL)
    rm.op(EF)
    rm.end_record()
(HERE / "rgb.rm").write_bytes(rm.bytes())
for c in range(3):
    expected.append(("rgb.rm", 0, c, rgb[c]))

# A colour table of 8 entries of 8 bits (word 8 = 3, as in Appendix B), its MAP values in their own record.
rm = Rm()
rm.header(5, 3, 1, 1, 8, 1, 3, [0])
lut = [[0, 255, 0, 255, 0, 255, 0, 255], [0, 0, 255, 255, 0, 0, 255, 255], [0, 0, 0, 0, 255, 255, 255, 255]]
for component in lut:
    for v in component:
        rm.op(MAP, v)
rm.end_record()
numbers = [1, 1, 1, 6, 7, 2, 2, 3, 3, 3, 0, 0, 0, 0, 5]
rm.op(SF)
rm.op(RL, 3); rm.op(COL, 1); rm.op(PD, 6); rm.op(PD, 7); rm.op(EL)
rm.op(RL, 2); rm.op(COL, 2); rm.op(RL, 3); rm.op(COL, 3); rm.op(EL)
rm.op(RL, 4); rm.op(COL, 0); rm.op(PD, 5); rm.op(EL)
rm.op(EF)
(HERE / "colortable.rm").write_bytes(rm.bytes())
expected.append(("colortable.rm", 0, 0, numbers))

# Two frames: 8-bit grey, then 16-bit grey whose values need a continuation.
rm = Rm()
rm.header(2, 1, 0, 0, 0, 1, 8, [0])
rm.op(SF); rm.op(PD, 10); rm.op(PD, 20); rm.op(EL); rm.op(EF)
rm.end_record()
rm.header(3, 1, 0, 0, 0, 1, 16, [0])
rm.op(SF); rm.op(PD, 65535); rm.op(RL, 2); rm.op(I, 4096); rm.op(EL); rm.op(EF)
(HERE / "two-frames.rm").write_bytes(rm.bytes())
expected.append(("two-frames.rm", 0, 0, [10, 20]))
expected.append(("two-frames.rm", 1, 0, [65535, 4096, 4096]))

with open(HERE / "expected.tsv", "w") as f:
    for name, image, channel, values in expected:
        f.write(f"{name}\t{image}\t{channel}\t{' '.join(map(str, values))}\n")
