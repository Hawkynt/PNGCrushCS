"""Writes expected.tsv: what GDAL's HF2, Terragen and Leveller drivers decode from each heightfield in a directory.

usage: capture_heightfield_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, GDAL's type, X of the first column, distance of columns, Y of the first row, distance of
rows, scale, offset, unit, SHA-256 of the cells as little-endian doubles, top row first.
"""
import hashlib
import pathlib
import sys
import warnings

import rasterio

warnings.filterwarnings("ignore")
EXTENSIONS = {".ter", ".hf2", ".hfz"}


def row(path):
    with rasterio.open(path) as grid:
        t = grid.transform
        cells = grid.read(1).astype("<f8")
        numbers = (t.c, t.a, t.f, t.e, grid.scales[0], grid.offsets[0])
        return (path.name, grid.driver, grid.width, grid.height, grid.dtypes[0], *(repr(float(v)) for v in numbers), grid.units[0] or "",
                hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).rglob("*") if p.suffix.lower() in EXTENSIONS):
        try:
            print(*row(path), sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(path.name, error, file=sys.stderr)
