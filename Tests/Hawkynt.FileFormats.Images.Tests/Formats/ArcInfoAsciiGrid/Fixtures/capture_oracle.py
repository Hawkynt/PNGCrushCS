"""Writes expected.tsv: what GDAL's AAIGrid driver decodes from each grid in a directory.

usage: capture_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, columns, rows, GDAL's type, no-data value, x origin, cell width, y origin (top), cell height,
SHA-256 of the cells as little-endian doubles, top row first, with every NaN as 7FF8000000000000.
"""
import hashlib
import pathlib
import sys

import numpy
import rasterio

for path in sorted(pathlib.Path(sys.argv[1]).iterdir()):
    if path.suffix.lower() not in (".asc", ".grd"):
        continue
    with rasterio.open(path, driver="AAIGrid") as grid:
        cells = grid.read(1).astype("<f8")
        cells[numpy.isnan(cells)] = float("nan")
        t = grid.transform
        print(path.name, grid.width, grid.height, grid.dtypes[0], grid.nodata, *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e)),
              hashlib.sha256(cells.tobytes()).hexdigest(), sep="\t")
