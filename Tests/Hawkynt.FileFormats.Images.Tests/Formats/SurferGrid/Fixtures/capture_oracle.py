"""Writes expected.tsv: what GDAL's GSAG, GSBG and GS7BG drivers decode from each grid in a directory.

usage: capture_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, GDAL's type, no-data value, x origin, cell width, y origin (top), cell height,
SHA-256 of the cells as little-endian doubles, top row first. Origin and size are 0 where GDAL gives none, which is so
for grids of a single column or row.
"""
import hashlib
import pathlib
import sys
import warnings

import rasterio

warnings.filterwarnings("ignore")
for path in sorted(pathlib.Path(sys.argv[1]).glob("*.grd")):
    with rasterio.open(path) as grid:
        cells = grid.read(1).astype("<f8")
        t = grid.transform
        place = (t.c, t.a, t.f, -t.e) if min(grid.width, grid.height) > 1 else (0, 0, 0, 0)
        print(path.name, grid.driver, grid.width, grid.height, grid.dtypes[0], repr(float(grid.nodata)), *(repr(float(v)) for v in place),
              hashlib.sha256(cells.tobytes()).hexdigest(), sep="\t")
