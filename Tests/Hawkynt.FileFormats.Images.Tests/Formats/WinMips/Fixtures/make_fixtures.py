"""Writes WinMiPS / IRIS pictures byte by byte from the header layout Siril reads (_pic_read_header).

Run with any Python 3 in this folder: python3 make_fixtures.py. Only the standard library is used. The bytes whose
meaning is not known are those of the IRIS sample m51.pic.
"""
import struct
from pathlib import Path

HERE = Path(__file__).parent


def header(width, height, planes, high, low, binning=(1, 1), window=(0, 0, 0, 0), date=b"", time=b""):
    h = bytearray(290)
    h[0:4] = struct.pack("<I", 0x012231FC)
    h[4:36] = b"." * 32
    h[58:68] = b"." * 10
    h[68:72] = struct.pack("<HH", width, height)
    h[72:80] = struct.pack("<4H", 16, 3, 1, 1)
    h[80:92] = struct.pack("<6h", *window, *binning)
    h[92:94] = struct.pack("<H", planes)
    h[94:94 + len(date)] = date
    h[104:104 + len(time)] = time
    h[118:122] = struct.pack("<hh", high, low)
    h[131:290] = b" " * 159
    h[210] = 0
    return bytes(h)


# Grey, values below the low and above the high threshold (-300 and -37 are 65236 and 65499 unsigned), binned 2 x 2 with a window, date and time.
grey = [(-300 + i * 263) for i in range(5 * 3)]
(HERE / "grey.pic").write_bytes(
    header(5, 3, 1, 3000, 200, binning=(2, 2), window=(1, 2, 10, 6), date=b"12/03/2001", time=b"21:04:33.5")
    + struct.pack("<15h", *grey))

# RGB, plane after plane.
rgb = [(p * 4000 + i * 731) % 32768 for p in range(3) for i in range(4 * 3)]
(HERE / "rgb.pic").write_bytes(header(4, 3, 3, 32767, 0) + struct.pack("<36h", *rgb))

# Thresholds that do not spread: high below low.
(HERE / "unspread.pic").write_bytes(header(3, 2, 1, 0, 0) + struct.pack("<6h", 0, 5, -5, 1000, 32767, 7))
