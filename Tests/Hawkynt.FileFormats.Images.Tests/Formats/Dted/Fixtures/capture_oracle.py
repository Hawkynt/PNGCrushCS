"""Writes expected.tsv: what GDAL's DTED driver decodes from each cell in a directory, with checksums verified.

usage: capture_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, columns, rows, x origin (left), post width, y origin (top), post height, SHA-256 of the heights as
little-endian 16-bit integers, top row first (empty where the file has a header only), then GDAL's
DTED_HorizontalDatum, DTED_VerticalDatum, DTED_NimaDesignator and DTED_Producer without the blanks after them.
"""
import hashlib
import pathlib
import sys

import rasterio

HEADER_ONLY = ("n43_coord_inverted.dt0", "w118n033_trunc.dt1")

for path in sorted(pathlib.Path(sys.argv[1]).iterdir()):
    if path.suffix not in (".dt0", ".dt1", ".dt2"):
        continue
    with rasterio.Env(DTED_VERIFY_CHECKSUM="YES", GDAL_PAM_ENABLED="NO"), rasterio.open(path, driver="DTED") as cell:
        heights = "" if path.name in HEADER_ONLY else hashlib.sha256(cell.read(1).astype("<i2").tobytes()).hexdigest()
        t, tags = cell.transform, cell.tags()
        print(path.name, cell.width, cell.height, *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e)), heights,
              *(tags.get("DTED_" + k, "").rstrip() for k in ("HorizontalDatum", "VerticalDatum", "NimaDesignator", "Producer")), sep="\t")
