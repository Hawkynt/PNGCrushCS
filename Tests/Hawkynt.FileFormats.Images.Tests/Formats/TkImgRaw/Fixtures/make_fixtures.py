"""Writes the fixtures TkImg's test images do not cover: big-endian (Motorola) files and files of other sizes.

Run with any Python 3: python3 make_fixtures.py (in this folder). Only the standard library is used.
"""
import struct
from pathlib import Path

HERE = Path(__file__).parent
SIZES = {"double": ("d", 8), "float": ("f", 4), "int": ("I", 4), "short": ("H", 2), "byte": ("B", 1)}


def header(width, height, channels, order, scan, kind):
    lines = [f"Magic=RAW", f"Width={width}", f"Height={height}", f"NumChan={channels}",
             f"ByteOrder={order}", f"ScanOrder={scan}", f"PixelType={kind}"]
    return "".join(line.ljust(19) + "\n" for line in lines).encode("ascii")


def parse(data):
    lines = data[:140].decode("ascii").split("\n")[:7]
    values = [line.split("=", 1)[1].strip() for line in lines]
    return int(values[1]), int(values[2]), int(values[3]), values[4], values[5], values[6]


def to_motorola(name):
    data = (HERE / f"tkimg-{name}.raw").read_bytes()
    width, height, channels, order, scan, kind = parse(data)
    code, size = SIZES[kind]
    count = width * height * channels
    values = struct.unpack(f"<{count}{code}", data[140:140 + count * size])
    (HERE / f"motorola-{name}.raw").write_bytes(header(width, height, channels, "Motorola", scan, kind) + struct.pack(f">{count}{code}", *values))


for name in ["short-3chan-bu", "int-2chan-td", "float-4chan-bu", "double-1chan-td", "byte-3chan-bu"]:
    to_motorola(name)

# Odd sizes, values over the whole range of each type, both orders.
(HERE / "gradient-short-1chan.raw").write_bytes(
    header(7, 5, 1, "Intel", "TopDown", "short") + struct.pack("<35H", *[(i * 1931) % 65536 for i in range(35)]))
(HERE / "gradient-int-3chan.raw").write_bytes(
    header(5, 3, 3, "Motorola", "BottomUp", "int") + struct.pack(">45I", *[(i * 97_123_457) % 4_294_967_296 for i in range(45)]))
(HERE / "gradient-float-2chan.raw").write_bytes(
    header(3, 4, 2, "Intel", "BottomUp", "float") + struct.pack("<24f", *[(i - 7) * 0.375 for i in range(24)]))
(HERE / "unpadded-byte-1chan.raw").write_bytes(
    b"Magic=RAW\nWidth=3\nHeight=2\nNumChan=1\nByteOrder=Intel\nScanOrder=TopDown\nPixelType=byte\n" + bytes([0, 51, 102, 153, 204, 255]))
