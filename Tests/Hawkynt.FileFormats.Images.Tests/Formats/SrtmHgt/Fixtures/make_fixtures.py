"""Makes the tiles in this folder with GDAL's SRTMHGT driver from n43.dt0 of GDAL's own tests.

usage: make_fixtures.py <n43.dt0> <directory>        (needs rasterio, which brings GDAL)

The whole-degree cell is enlarged from 121 to 1201 posts as GDAL's autotest does. Where the driver cannot
write a kind of tile (bytes, fractions), its posts are packed here and GDAL is only the reader.
"""
import gzip
import pathlib
import sys
import zipfile

import numpy
import rasterio
from rasterio.transform import Affine

source, target = sys.argv[1], pathlib.Path(sys.argv[2])
EPOCH = (1980, 1, 1, 0, 0, 0)


def pack(name, inner, data):
    entry = zipfile.ZipInfo(inner, EPOCH)
    entry.compress_type = zipfile.ZIP_DEFLATED
    with zipfile.ZipFile(target / name, "w") as archive:
        archive.writestr(entry, data, compresslevel=9)


def create(folder, name, heights, west, north):
    rows, columns = heights.shape
    x, y = 1 / (columns - 1), 1 / (rows - 1)
    profile = dict(width=columns, height=rows, count=1, dtype="int16", crs="EPSG:4326", nodata=-32768,
                   transform=Affine(x, 0, west - x / 2, 0, -y, north + y / 2))
    with rasterio.MemoryFile() as memory:
        with memory.open(driver="GTiff", **profile) as tif:
            tif.write(heights, 1)
        with memory.open() as tif:
            rasterio.shutil.copy(tif, folder / name, driver="SRTMHGT")
    data = (folder / name).read_bytes()
    (folder / name).unlink()
    return data


import rasterio.shutil  # noqa: E402

with rasterio.Env(GDAL_PAM_ENABLED="NO"):
    with rasterio.open(source) as cell:
        heights = cell.read(1)
    large = heights[(numpy.arange(1201) * 121 // 1201)][:, (numpy.arange(1201) * 121 // 1201)].astype("int16")
    pack("N43W080.SRTMGL1.hgt.zip", "N43W080.hgt", create(target, "N43W080.hgt", large, -80, 44))

    # A made-up shore: below the sea, above it, and holes in the middle.
    shore = large - 200
    shore[500:520, 700:900] = -32768
    data = create(target, "S01E006.hgt", shore, 6, 0)
    with open(target / "S01E006.hgt.gz", "wb") as file, gzip.GzipFile("S01E006.hgt", "wb", 9, file, mtime=0) as stream:
        stream.write(data)

rows, columns = numpy.mgrid[0:3601, 0:3601]
pack("N43W080.SRTMSWBD.raw.zip", "N43W080.raw", ((rows // 300 + columns // 400) % 2 * 255).astype("u1").tobytes())
