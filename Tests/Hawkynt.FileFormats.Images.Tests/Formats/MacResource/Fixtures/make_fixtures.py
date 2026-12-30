"""Makes the resource files of this folder: make_fixtures.py [folder]. Nothing of the package is used."""
import binascii
import os
import random
import struct
import sys

folder = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
rnd = random.Random(1040)


def noise(count):
    return bytes(rnd.randrange(256) for _ in range(count))


def fork(resources, system=bytes(240), attributes=0):
    """resources: (type, id, data[, name[, attributes]])"""
    types, data, places = {}, b"", []
    for r in resources:
        places.append(len(data))
        data += struct.pack(">I", len(r[2])) + r[2]
        types.setdefault(r[0], []).append(len(places) - 1)
    references, names = b"", b""
    listed = b""
    for kind, members in types.items():
        listed += struct.pack(">4sHH", kind, len(members) - 1, 2 + 8 * len(types) + len(references))
        for i in members:
            r = resources[i]
            name = r[3] if len(r) > 3 else None
            at = 0xFFFF
            if name is not None:
                at = len(names)
                names += bytes([len(name)]) + name
            references += struct.pack(">hHII", r[1], at, (r[4] if len(r) > 4 else 0) << 24 | places[i], 0)
    listed = struct.pack(">H", (len(types) - 1) & 0xFFFF) + listed + references
    start = 16 + len(system)
    header = struct.pack(">4I", start, start + len(data), len(data), 28 + len(listed) + len(names))
    return header + system + data + header + bytes(6) + struct.pack(">HHH", attributes, 28, 28 + len(listed)) + listed + names


def pack(rows, bits, stride):
    result = b""
    for row in rows:
        line = bytearray(stride)
        for x, value in enumerate(row):
            line[x * bits // 8] |= value << (8 - bits - x * bits % 8)
        result += bytes(line)
    return result


def picture(width, height, colours):
    return [[rnd.randrange(colours) for _ in range(width)] for _ in range(height)]


def table(colours, numbers=None, flags=0):
    result = struct.pack(">IHH", 0, flags, colours - 1)
    for i in range(colours):
        result += struct.pack(">H3H", numbers[i] if numbers else i, *(rnd.randrange(65536) for _ in range(3)))
    return result


def pixmap(width, height, bits, stride, at=0, left=0, top=0):
    return struct.pack(">IH4h2HIII4HIII", 0, stride | 0x8000, top, left, top + height, left + width, 0, 0, 0, 72 << 16, 72 << 16, 0, bits, 1, bits, 0, at, 0)


def bitmap(width, height, stride):
    return struct.pack(">IH4h", 0, stride, 0, 0, height, width)


def cicn(width, height, bits, colours, black_and_white=True, extra=0, left=0, top=0, numbers=None):
    stride, narrow = (width * bits + 15) // 16 * 2 + extra, (width + 15) // 16 * 2
    result = pixmap(width, height, bits, stride, left=left, top=top) + bitmap(width, height, narrow)
    result += (bitmap(width, height, narrow) if black_and_white else bytes(14)) + bytes(4)
    result += pack(picture(width, height, 2), 1, narrow)
    if black_and_white:
        result += pack(picture(width, height, 2), 1, narrow)
    values = [[numbers[v] for v in row] for row in picture(width, height, colours)] if numbers else picture(width, height, colours)
    return result + table(colours, numbers) + pack(values, bits, stride)


def crsr(bits, colours):
    pixels = pack(picture(16, 16, colours), bits, 2 * bits)
    head = struct.pack(">HIIIHI", 0x8001, 96, 146, 0, 0, 0) + noise(64) + struct.pack(">hhII", 3, 5, 0, 0)
    return head + pixmap(16, 16, bits, 2 * bits, 146 + len(pixels)) + pixels + table(colours)


def ppat(width, height, bits, colours):
    stride = (width * bits + 15) // 16 * 2
    pixels = pack(picture(width, height, colours), bits, stride)
    return struct.pack(">HIIIHI", 1, 28, 78, 0, 0xFFFF, 0) + noise(8) + pixmap(width, height, bits, stride, 78 + len(pixels)) + pixels + table(colours)


def picture_1():
    """Version 1: a clip region, then 12 x 9 pixels in black and white."""
    body = struct.pack(">4h", 0, 0, 9, 12) + b"\x11\x01" + b"\x01" + struct.pack(">H4h", 10, 0, 0, 9, 12)
    body += b"\x90" + struct.pack(">H4h4h4hH", 2, 0, 0, 9, 12, 0, 0, 9, 12, 0, 0, 9, 12, 0) + pack(picture(12, 9, 2), 1, 2) + b"\xFF"
    return struct.pack(">H", 2 + len(body)) + body


def picture_2(shape=False):
    """Version 2: 10 x 7 pixels in 24 bits, behind a line where told so."""
    body = struct.pack(">4h", 0, 0, 7, 10) + struct.pack(">HHH", 0x11, 0x02FF, 0x0C00) + struct.pack(">hhII4hI", -2, 0, 72 << 16, 72 << 16, 0, 0, 7, 10, 0)
    if shape:
        body += struct.pack(">H4h", 0x20, 0, 0, 5, 5)
    body += struct.pack(">HI", 0x9A, 0xFF) + struct.pack(">H4h2HIII4HIII", 40 | 0x8000, 0, 0, 7, 10, 0, 4, 0, 72 << 16, 72 << 16, 16, 32, 3, 8, 0, 0, 0)
    body += struct.pack(">4h4hH", 0, 0, 7, 10, 0, 0, 7, 10, 0)
    for _ in range(7):
        body += bytes([31, 29]) + noise(30)
    return struct.pack(">H", (len(body) + 4) & 0xFFFF) + body + struct.pack(">H", 0xFF)


large, small, mini = noise(128), noise(32), noise(24)
icons = [
    (b"ICON", 128, noise(128), b"Symbol"),
    (b"ICN#", 128, large + noise(128), b"B\x9fro"), (b"icl4", 128, noise(512)), (b"icl8", 128, bytes(range(256)) * 4),
    (b"ics#", 128, small + noise(32)), (b"ics4", 128, noise(128)), (b"ics8", 128, noise(256)),
    (b"icm#", 128, mini + noise(24)), (b"icm4", 128, noise(96)), (b"icm8", 128, noise(192)),
    (b"icl8", 129, bytes(range(256)) * 4, b"no mask"), (b"icl4", 129, bytes(range(0, 256, 17)) * 32),
    (b"SICN", -5, noise(96)), (b"CURS", 1000, noise(64) + struct.pack(">hh", 7, -2)), (b"PAT ", 200, noise(8)),
    (b"PAT#", 0, struct.pack(">H", 3) + noise(24)),
    (b"TEXT", 128, b"not a picture"),
]
colour = [
    (b"cicn", 128, cicn(32, 32, 8, 200)), (b"cicn", 129, cicn(21, 5, 4, 16)), (b"cicn", 130, cicn(9, 7, 2, 4)),
    (b"cicn", 131, cicn(17, 3, 1, 2)), (b"cicn", 132, cicn(16, 16, 4, 9, black_and_white=False, extra=4)),
    (b"cicn", 133, cicn(12, 6, 8, 5, left=-3, top=40, numbers=[7, 9, 255, 3, 128])),
    (b"crsr", 128, crsr(1, 2)), (b"crsr", 129, crsr(2, 4)), (b"crsr", 130, crsr(4, 16)), (b"crsr", 131, crsr(8, 77)),
    (b"ppat", 128, ppat(8, 8, 4, 12)), (b"ppat", 129, ppat(64, 32, 8, 256)), (b"ppat", 130, ppat(16, 8, 1, 2)),
    (b"ppat", 131, struct.pack(">H", 0) + noise(26)), (b"ppat", 132, struct.pack(">H", 2) + noise(26)),
]
lists = [ppat(8, 8, 2, 3), ppat(16, 16, 4, 11)]
colour.append((b"ppt#", 128, struct.pack(">HII", 2, 10, 10 + len(lists[0])) + b"".join(lists)))
pictures = [
    (b"PICT", 128, picture_1()), (b"PICT", 129, picture_2()), (b"PICT", 130, picture_2(shape=True), b"with a line"),
    (b"ICON", 1, noise(100), b"too short"),
]
few = [(b"cicn", 128, cicn(20, 11, 4, 16), b"one"), (b"STR ", 128, b"\x03abc", None, 0x20)]


def apple(magic, parts):
    """parts: (id, place, data)"""
    result = bytearray(struct.pack(">II16sH", magic, 0x00020000, b"Mac OS X        ", len(parts)))
    for kind, place, data in parts:
        result += struct.pack(">III", kind, place, len(data))
    for _, place, data in sorted(parts, key=lambda part: part[1]):
        result += bytes(place - len(result)) + data
    return bytes(result)


def macbinary(data, resources, comment=b"", second=b""):
    pad = lambda b: b + bytes(-len(b) % 128)
    header = bytearray(128)
    header[1:9] = b"\x07A\x8dkte.x"
    header[65:73] = b"rsrcRSED"
    header[83:91] = struct.pack(">II", len(data), len(resources))
    header[99:101] = struct.pack(">H", len(comment))
    header[120:122] = struct.pack(">H", len(second))
    header[122:124] = b"\x81\x81"
    header[124:126] = struct.pack(">H", binascii.crc_hqx(bytes(header[:124]), 0))
    return pad(bytes(header)) + pad(second) + pad(data) + pad(resources) + pad(comment)


files = {
    "icons.rsrc": fork(icons, attributes=0x80),
    "colour.rsrc": fork(colour),
    "pictures.rsrc": fork(pictures, system=noise(240)),
    "apple-double.rsrc": apple(0x00051607, [(9, 50, noise(32)), (2, 82, fork(few))]),
    "apple-single.rsrc": apple(0x00051600, [(1, 90, b"the data fork"), (3, 80, b"Name"), (2, 120, fork(few))]),
    "mac-binary.rsrc": macbinary(b"", fork(few), b"a comment"),
    "mac-binary-data.rsrc": macbinary(b"the data fork", fork(few), second=noise(20)),
}
for name, content in files.items():
    with open(os.path.join(folder, name), "wb") as out:
        out.write(content)
