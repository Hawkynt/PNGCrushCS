"""Puts the one picture of an H.266 byte stream into a HEIF file:
vvc-item.py in.vvc out.heif width height bits chroma_format_idc matrix"""
import re
import struct
import sys

source, target = sys.argv[1:3]
width, height, bits, chroma, matrix = map(int, sys.argv[3:])


def box(kind, *parts):
    data = b"".join(parts)
    return struct.pack(">I4s", len(data) + 8, kind) + data


def full(kind, *parts, version=0, flags=0):
    return box(kind, struct.pack(">I", version << 24 | flags), *parts)


units = [u.rstrip(b"\0") for u in re.split(b"\0\0\1", open(source, "rb").read())[1:]]
sets = [u for u in units if 14 <= u[1] >> 3 <= 16]
picture = b"".join(struct.pack(">I", len(u)) + u for u in units if u not in sets)
profile = 65 if chroma < 3 else 97
record = struct.pack(
    ">BHBBBBBBHHHB", 0xFF, 1 << 4 | chroma, (bits - 8) << 5 | 0x1F, 1, profile << 1, 0x30, 0x80, 0, width, height, 0, len(sets))
for unit in sets:
    record += struct.pack(">BHH", 0x80 | unit[1] >> 3, 1, len(unit)) + unit

properties = box(
    b"ipco", full(b"vvcC", record), full(b"ispe", struct.pack(">II", width, height)),
    box(b"colr", b"nclx", struct.pack(">HHHB", 1, 13, matrix, 0x80)), full(b"pixi", bytes([3, bits, bits, bits])))
associations = full(b"ipma", struct.pack(">IHB", 1, 1, 4), bytes([0x81, 2, 3, 4]))


def meta(offset):
    return full(
        b"meta", full(b"hdlr", bytes(4), b"pict", bytes(13)), full(b"pitm", struct.pack(">H", 1)),
        full(b"iloc", struct.pack(">BBHHHHII", 0x44, 0, 1, 1, 0, 1, offset, len(picture))),
        full(b"iinf", struct.pack(">H", 1), full(b"infe", struct.pack(">HH", 1, 0), b"vvc1\0", version=2)),
        box(b"iprp", properties, associations))


start = box(b"ftyp", b"vvic", bytes(4), b"mif1vvicmiaf")
with open(target, "wb") as file:
    file.write(start + meta(len(start) + len(meta(0)) + 8) + box(b"mdat", picture))
