"""Regenerates the expected readings of the embroidery fixtures beside this script.

Usage: python3 generate.py          (needs pyembroidery 1.5.1 and olefile)

1. Builds the crafted fixtures (crafted-*) for the formats with no sample that may be committed:
   each is one small design, encoded here byte for byte to the layout pyembroidery's reader for
   that format decodes, and checked by reading it back with that reader.
2. Reads every fixture with the matching pyembroidery reader module and writes what it read as
   <file>.stitches.txt: one "x,y,COMMAND" line per stitch list entry (NEEDLE_SET carries its
   needle as NEEDLE_SET:n), then "META key=value" lines and "THREAD #rrggbb,description,catalog,chart"
   lines.
3. For the ZXY fixtures also writes <file>.blocks-skipped.stitches.txt: pyembroidery's ZXY record
   decoder run from after the last 0xF0 block, the reading ZskZxyReader documents.
4. For the Wilcom EMB fixtures writes <file>.previews.txt: the SHA-256 and length of each preview
   stream after the 4-byte length and zlib inflate, extracted with olefile.
"""
import hashlib
import io
import os
import struct
import sys
import zlib

import pyembroidery as p
from pyembroidery import (A10oReader, A100Reader, BroReader, DsbReader, DszReader, EmdReader, ExyReader,
                          FxyReader, GtReader, InbReader, JpxReader, MitReader, NewReader, SpxReader, StcReader,
                          StxReader, TapReader, TbfReader, ZhsReader, ZxyReader)

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT",
         p.NEEDLE_SET: "NEEDLE_SET"}
READERS = {".10o": A10oReader, ".100": A100Reader, ".101": A100Reader, ".bro": BroReader, ".dsb": DsbReader,
           ".dsz": DszReader, ".emd": EmdReader, ".exy": ExyReader, ".fxy": FxyReader, ".gt": GtReader,
           ".inb": InbReader, ".jpx": JpxReader, ".mit": MitReader, ".new": NewReader, ".spx": SpxReader,
           ".stc": StcReader, ".stx": StxReader, ".tap": TapReader, ".tbf": TbfReader, ".zhs": ZhsReader,
           ".z01": ZxyReader, ".zxy": ZxyReader}

# One design for every crafted fixture, in tenths of a millimetre, Y down: a square outline,
# a jump, a colour change, a zigzag, the end. Even numbers throughout so MIT's 0.2 mm unit holds it.
SQUARE = [(0, 0), (40, 0), (40, 40), (0, 40), (0, 0)]
ZIGZAG = [(60, 10), (70, 30), (80, 10), (90, 30), (100, 10)]


def relative(points, start):
    x, y = start
    for nx, ny in points:
        yield nx - x, ny - y
        x, y = nx, ny


def dst_records():
    pattern = p.EmbPattern()
    for x, y in SQUARE:
        pattern.stitch_abs(x, y)
    pattern.color_change()
    pattern.move_abs(*ZIGZAG[0])
    for x, y in ZIGZAG[1:]:
        pattern.stitch_abs(x, y)
    pattern.end()
    out = io.BytesIO()
    p.write_dst(pattern, out)
    return out.getvalue()[512:]


def z_record(dx, dy, control):
    """y, x, control: y is read negated and flipped by 0x20, x flipped by 0x40."""
    if dx < 0:
        control |= 0x40
    if dy > 0:
        control |= 0x20
    return bytes([abs(dy), abs(dx), control])


def z_records(needles=True):
    out = bytearray()
    if needles:
        out += bytes([0, 0, 0x83 + 2 * 1])  # needle 1
    for dx, dy in relative(SQUARE, (0, 0)):
        out += z_record(dx, dy, 0x80)
    if needles:
        out += bytes([0, 0, 0x83 + 2 * 2])  # needle 2
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    out += z_record(dx, dy, 0x81)
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        out += z_record(dx, dy, 0x80)
    out += bytes([0, 0, 0x9B])  # trim
    out += b"\x1a"
    return bytes(out)


def dst_header(label):
    text = "LA:%-16s\rST:%7d\rCO:%3d\r+X:%5d\r-X:%5d\r+Y:%5d\r-Y:%5d\rAX:+%5d\rAY:+%5d\rMX:+%5d\rMY:+%5d\rPD:%6s\r" % (
        label, 14, 1, 100, 0, 0, 40, 0, 0, 0, 0, "******")
    return text.encode("ascii") + b"\x1a" + b" " * (511 - len(text))


def crafted_exy():
    return b"0" * 128 + bytes(128) + dst_records()


def crafted_fxy():
    return b"0" * 128 + bytes(128) + z_records()


def crafted_gt():
    return dst_header("CRAFTED GT") + z_records()


def mit_byte(value, control_bits):
    magnitude = abs(value) // 2
    assert magnitude < 32
    return (0x80 if value < 0 else 0) | (control_bits << 5) | magnitude


def mit_record(dx, dy, control):
    # x from byte 0, y read negated from byte 1; control is (b0 bits 5-6) << 2 | (b1 bits 5-6).
    return bytes([mit_byte(dx, control >> 2), mit_byte(-dy, control & 3)])


def crafted_mit():
    out = bytearray()
    for dx, dy in relative(SQUARE, (0, 0)):
        out += mit_record(dx, dy, 0b0111)
    out += mit_record(0, 0, 0b1000)  # colour change, after a 0b0111 record
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    while dx or dy:  # jumps of at most 31 units of 0.2 mm
        sx = max(-60, min(60, dx))
        sy = max(-60, min(60, dy))
        out += mit_record(sx, sy, 0b1100)
        dx, dy = dx - sx, dy - sy
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        out += mit_record(dx, dy, 0b0111)
    out += mit_record(0, 0, 0b0000)  # end
    return bytes(out)


def new_record(dx, dy, control):
    if dx < 0:
        control |= 0x40
    if dy > 0:
        control |= 0x20
    return bytes([abs(dx), abs(dy), control])


def crafted_new():
    body = bytearray()
    for dx, dy in relative(SQUARE, (0, 0)):
        body += new_record(dx, dy, 0)
    body += new_record(0, 0, 0x02)  # colour change
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    body += new_record(dx, dy, 0x01)
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        body += new_record(dx, dy, 0)
    body += bytes([0, 0, 0x11])  # end
    return struct.pack("<H", len(body) // 3) + bytes(body)


def stc_record(dx, dy, control):
    return bytes([dx & 0xFF, -dy & 0xFF, control])


def crafted_stc():
    head = b"DESIGN:crafted \tSTITCHES:     12\n\r\0"
    out = bytearray(head + b" " * (0x28 - len(head)))
    out += bytes([0, 0, 2 + 1])  # needle 1
    for dx, dy in relative(SQUARE, (0, 0)):
        out += stc_record(dx, dy, 1)
    out += bytes([0, 0, 2 + 2])  # needle 2
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    out += stc_record(dx, dy, 0)
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        out += stc_record(dx, dy, 1)
    out += bytes([0, 0, 25])  # end
    return bytes(out)


def zhs_bits(x, y):
    """x's even bits go to byte 1 and odd bits to byte 2; y the other way round."""
    x &= 0xFF
    y &= 0xFF
    b1 = (x & 0x55) | (y & 0xAA)
    b2 = (x & 0xAA) | (y & 0x55)
    return b1, b2


def zhs_record(control, dx, dy):
    b1, b2 = zhs_bits(dx, -dy)
    return bytes([control, b1, b2])


def crafted_zhs():
    threads = [0xED171F, 0x0A55A3]
    text = "&$Madeira&#Red&#1147AB&$Madeira&#Blue&#1076CD".encode("utf8")
    header = bytes([len(threads)]) + b"".join(struct.pack(">I", t)[1:] for t in threads) + struct.pack("<H", len(text)) + text
    stitches = bytearray()
    for dx, dy in relative(SQUARE, (0, 0)):
        stitches += zhs_record(0x02, dx, dy)
    stitches += bytes([0x10, 0x12, 0x34])  # a checksum record, skipped
    stitches += zhs_record(0x04, 0, 0)  # colour change
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    stitches += zhs_record(0x41, 3, 0)  # unmapped: its move carries into the next record
    stitches += zhs_record(0x01, dx - 3, dy)
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        stitches += zhs_record(0x02, dx, dy)
    stitches += zhs_record(0x02, 63, 0)  # read as 64: pyembroidery widens 63 and up by one
    stitches += zhs_record(0x80, 0, 0)  # end
    fixed = bytearray(b"HSING11" + bytes(0x20 - 7))
    stitch_start = len(fixed)
    header_start = stitch_start + len(stitches)
    fixed[0x0F:0x13] = struct.pack("<I", stitch_start)
    fixed[0x13:0x17] = struct.pack("<I", header_start)
    return bytes(fixed + stitches + header)


def exp_stitch(dx, dy):
    return bytes([dx & 0xFF, -dy & 0xFF])


def crafted_jpx():
    stitches = bytearray()
    for dx, dy in relative(SQUARE, (0, 0)):
        stitches += exp_stitch(dx, dy)
    dx, dy = ZIGZAG[0][0] - SQUARE[-1][0], ZIGZAG[0][1] - SQUARE[-1][1]
    stitches += b"\x80\x01" + exp_stitch(dx, dy)  # colour change, then the move it carries
    for dx, dy in relative(ZIGZAG[1:], ZIGZAG[0]):
        stitches += exp_stitch(dx, dy)
    stitches += b"\x80\x02" + exp_stitch(-10, 5)  # a jump
    stitches += exp_stitch(4, 4)
    stitches += b"\x80\x10\x00\x00"  # end
    colours = [7, 21]
    head = bytearray(0x3C + 4 * len(colours) + 8)
    struct.pack_into("<I", head, 0, len(head))
    struct.pack_into("<I", head, 0x20, len(colours))
    for i, c in enumerate(colours):
        struct.pack_into("<I", head, 0x3C + 4 * i, c)
    return bytes(head + stitches)


def crafted_spx():
    head = bytearray(b"%spx%" + bytes(0x11E - 5))
    out = bytearray()
    for i, (dx, dy) in enumerate(relative(SQUARE + ZIGZAG, (0, 0))):
        c = (i % 3) - 1  # subtracted from Y
        out += b"\x00\x01" + struct.pack(">h", -(dy + c)) + struct.pack(">h", dx) + struct.pack("b", c) + b"\x00\x00"
    return bytes(head + out)


CRAFTED = [("crafted-exy.exy", crafted_exy), ("crafted-fxy.fxy", crafted_fxy), ("crafted-gt.gt", crafted_gt),
           ("crafted-mit.mit", crafted_mit), ("crafted-new.new", crafted_new), ("crafted-stc.stc", crafted_stc),
           ("crafted-zhs.zhs", crafted_zhs), ("crafted-jpx.jpx", crafted_jpx), ("crafted-spx.spx", crafted_spx)]


def read(path, data=None):
    reader = READERS[os.path.splitext(path)[1].lower()]
    pattern = p.EmbPattern()
    reader.read(io.BytesIO(data if data is not None else open(path, "rb").read()), pattern, None)
    return pattern


def dump(pattern, path):
    with open(path, "w", newline="\n") as out:
        for x, y, command in pattern.stitches:
            name = NAMES[command & p.COMMAND_MASK]
            if command & p.COMMAND_MASK == p.NEEDLE_SET:
                name += ":%d" % (((command & p.NEEDLE_MASK) >> 16) - 1)
            out.write("%d,%d,%s\n" % (int(round(x)), int(round(y)), name))
        for key in sorted(pattern.extras):
            out.write("META %s=%s\n" % (key, pattern.extras[key]))
        for thread in pattern.threadlist:
            out.write("THREAD %s,%s,%s,%s\n" % (thread.hex_color(), thread.description or "",
                                                thread.catalog_number or "", thread.chart or ""))


def skip_blocks(data):
    at = 0
    while at + 3 <= len(data) and data[at] == 0xF0:
        at += 3 + struct.unpack(">H", data[at + 1:at + 3])[0]
    return at


def previews(path, out_path):
    import olefile
    ole = olefile.OleFileIO(path)
    with open(out_path, "w", newline="\n") as out:
        for name in ("TRUEVIEW_ICON", "DESIGN_ICON"):
            raw = ole.openstream(name).read()
            inflated = zlib.decompress(raw[4:])
            assert len(inflated) == struct.unpack("<I", raw[:4])[0]
            out.write("%s %d %s\n" % (name, len(inflated), hashlib.sha256(inflated).hexdigest()))


def main():
    for name, build in CRAFTED:
        data = build()
        with open(os.path.join(HERE, name), "wb") as out:
            out.write(data)
        pattern = read(name, data)
        sewn = sum(1 for s in pattern.stitches if s[2] & p.COMMAND_MASK == p.STITCH)
        assert sewn >= 8, (name, pattern.stitches)
        print(name, len(pattern.stitches), "entries", pattern.bounds())

    for name in sorted(os.listdir(HERE)):
        path = os.path.join(HERE, name)
        ext = os.path.splitext(name)[1].lower()
        if ext == ".emb":
            previews(path, path + ".previews.txt")
        if ext not in READERS:
            continue
        dump(read(path), path + ".stitches.txt")
        if ext in (".z01", ".zxy"):
            data = open(path, "rb").read()
            pattern = p.EmbPattern()
            ZxyReader.read_zxy_stitches(io.BytesIO(data[skip_blocks(data):]), pattern)
            dump(pattern, path + ".blocks-skipped.stitches.txt")


if __name__ == "__main__":
    sys.exit(main())
