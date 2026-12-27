"""Writes gdal-*.bil and expected.tsv: what GDAL's EHdr driver makes of the rasters in a directory.

usage: capture_oracle.py <directory>        (needs rasterio, which brings GDAL)

The gdal-* rasters are written by GDAL first; then every raster but the spec-* ones is read by it. Columns: file,
columns, rows, bands, GDAL's type, no-data value, the six terms of the geotransform, SHA-256 of the values as
little-endian doubles, band after band, top row first, with every NaN as 7FF8000000000000.
"""
import hashlib
import os
import pathlib
import sys
import warnings

import numpy
os.environ["GDAL_PAM_ENABLED"] = "NO"  # no .aux.xml beside the files

import rasterio
from rasterio.transform import Affine

warnings.filterwarnings("ignore")
folder = pathlib.Path(sys.argv[1])
random = numpy.random.RandomState(1999)
place = Affine(0.25, 0, -80, 0, -0.5, 43)


def write(name, values, **options):
    bands, height, width = values.shape
    with rasterio.open(folder / name, "w", driver="EHdr", width=width, height=height, count=bands, dtype=values.dtype, **options) as raster:
        raster.write(values)


# GDAL says one bit and then stores a byte a sample.
write("gdal-nbits1.bil", random.randint(0, 2, (2, 5, 13)).astype("uint8"), NBITS=1)
write("gdal-byte-rgb.bil", random.randint(0, 256, (3, 6, 7)).astype("uint8"), transform=place)
write("gdal-int8.bil", random.randint(-128, 128, (1, 3, 5)).astype("int8"))
write("gdal-uint32.bil", random.randint(0, 2**32, (1, 4, 4), dtype="uint64").astype("uint32"))
write("gdal-int32.bil", random.randint(-2**31, 2**31, (4, 4, 3), dtype="int64").astype("int32"), nodata=-9999)

# Layouts GDAL reads and never writes, with the high byte first and a header of somebody else's before the data.
a = random.randint(0, 65536, (3, 4, 5))
for name, order in (("gdal-reads-pixels.bip", (1, 2, 0)), ("gdal-reads-bands.bsq", (0, 1, 2))):
    path = folder / name
    path.write_bytes(b"\x7f" * 10 + a.transpose(order).astype(">u2").tobytes())
    path.with_suffix(".hdr").write_text(f"NROWS 4\nNCOLS 5\nNBANDS 3\nNBITS 16\nBYTEORDER M\nLAYOUT {path.suffix[1:].upper()}\nSKIPBYTES 10\n", newline="\n")

# A place in a world file, turned.
(folder / "gdal-reads-world.bil").write_bytes(bytes(range(12)))
(folder / "gdal-reads-world.hdr").write_text("NROWS 3\nNCOLS 4\n", newline="\n")
(folder / "gdal-reads-world.blw").write_text("2.0\n0.5\n0.25\n-3.0\n1000.0\n2000.0\n", newline="\n")

# A geographic place in seconds.
(folder / "gdal-reads-seconds.bil").write_bytes(bytes(range(12)))
(folder / "gdal-reads-seconds.hdr").write_text("NROWS 3\nNCOLS 4\nULXMAP -36000\nULYMAP 72000\nXDIM 30\nYDIM 30\n", newline="\n")
(folder / "gdal-reads-seconds.prj").write_text("Projection    GEOGRAPHIC\nDatum         WGS84\nUnits         DS\nParameters\n", newline="\n")

with open(folder / "expected.tsv", "w", newline="\n") as table:
    for path in sorted(folder.iterdir()):
        if path.suffix not in (".bil", ".bip", ".bsq", ".flt") or path.name.startswith(("spec-", "wc_")):
            continue
        with rasterio.open(path, driver="EHdr") as raster:
            values = raster.read().astype("<f8")
            values[numpy.isnan(values)] = float("nan")
            print(path.name, raster.width, raster.height, raster.count, raster.dtypes[0], raster.nodata, *(repr(float(v)) for v in raster.transform.to_gdal()),
                  hashlib.sha256(values.tobytes()).hexdigest(), sep="\t", file=table)
