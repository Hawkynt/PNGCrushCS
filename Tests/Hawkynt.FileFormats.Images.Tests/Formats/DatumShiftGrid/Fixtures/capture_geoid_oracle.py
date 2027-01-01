"""Writes expected-geoid.tsv: what GDAL's BYN and ISG drivers decode from each grid in a directory.

usage: capture_geoid_oracle.py <directory> > expected-geoid.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, GDAL's type, west edge, cell width, north edge, cell height, scale, number without data,
SHA-256 of the cells in GDAL's type (16-bit numbers as 32-bit ones), little-endian, top row first.
"""
import hashlib
import pathlib
import sys
import warnings

import rasterio

warnings.filterwarnings("ignore")
EXTENSIONS = {".byn", ".err", ".isg"}


def row(path):
    with rasterio.open(path) as grid:
        t = grid.transform
        kind = grid.dtypes[0]
        cells = grid.read(1).astype("<f4" if kind == "float32" else "<i4")
        return (path.name, grid.driver, grid.width, grid.height, kind, *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e, grid.scales[0], grid.nodata)),
                hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).rglob("*") if p.suffix.lower() in EXTENSIONS):
        try:
            print(*row(path), sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(path.name, error, file=sys.stderr)
