"""Makes the cells GDAL's tests have no example of, for GDAL and the reader to agree on.

usage: make_variants.py <directory>        (needs rasterio, which brings GDAL)

gdal-s73w069.dt0      written by GDAL's DTED driver: heights below sea level, posts without data, zone III
twos-complement.dt0   the same cell with its negatives in two's complement, as some producers store them
falconview.dt0        the same cell with its header fields where GDAL finds them in FalconView's files
"""
import pathlib
import struct
import sys

import numpy
import rasterio
from rasterio.transform import from_origin

folder = pathlib.Path(sys.argv[1])
y, x = numpy.mgrid[0:121, 0:41]
heights = (x * 37 - y * 19 + x * y % 23).astype("int16")
heights[(x - 20) ** 2 + (y - 60) ** 2 < 60] = -32767
target = folder / "gdal-s73w069.dt0"
with rasterio.Env(GDAL_PAM_ENABLED="NO"):
    from rasterio.io import MemoryFile
    from rasterio.shutil import copy
    with MemoryFile() as memory:
        with memory.open(driver="GTiff", width=41, height=121, count=1, dtype="int16", crs="EPSG:4326", nodata=-32767,
                         transform=from_origin(-69 - 1 / 80, -72 + 1 / 240, 1 / 40, 1 / 120)) as source:
            source.write(heights, 1)
        with memory.open() as source:
            copy(source, target, driver="DTED")

cell = target.read_bytes()
SIZE, START = 12 + 121 * 2, 3428


def with_columns(change):
    out = bytearray(cell[:START])
    for at in range(START, len(cell), SIZE):
        body = cell[at:at + 8] + b"".join(struct.pack(">H", change(v)) for v in struct.unpack(">121H", cell[at + 8:at + SIZE - 4]))
        out += body + struct.pack(">I", sum(body))
    return bytes(out)


(folder / "twos-complement.dt0").write_bytes(with_columns(lambda v: v if v < 0x8000 or v == 0xFFFF else 0x10000 - (v & 0x7FFF)))

uhl, dsi = bytearray(b"UHL1" + b" " * 76), bytearray(b"DSIU" + b" " * 644)
uhl[8:16], uhl[24:32], uhl[40:44], uhl[44:48], uhl[56:60], uhl[60:63] = cell[4:12], cell[12:20], cell[20:24], cell[24:28], b"0030", b"U  "
dsi[118:123], dsi[189:197], dsi[267:270], dsi[270:275], dsi[562:566], dsi[566:570] = b"DTED0", b"US  TEST", b"MSL", b"WGS84", b"0041", b"0121"
(folder / "falconview.dt0").write_bytes(bytes(uhl + dsi) + cell[728:])
