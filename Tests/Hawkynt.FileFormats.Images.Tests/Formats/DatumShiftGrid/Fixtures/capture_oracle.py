"""Writes expected.tsv: what GDAL's NTv2 and GTX drivers decode from each grid in a directory.

usage: capture_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, number of the picture, columns, rows, GDAL's type, west edge, cell width, north edge, cell height,
nodes without data, name of the sub-grid, SHA-256 of the cells as little-endian doubles, top row first.
"""
import hashlib
import pathlib
import sys
import warnings

import rasterio

warnings.filterwarnings("ignore")


def rows(path):
    with rasterio.open(path) as first:
        count = len(first.subdatasets) if first.driver == "NTv2" else 0
    for number, name in enumerate([f"NTv2:{i}:{path}" for i in range(count)] or [str(path)]):
        with rasterio.open(name) as grid:
            t = grid.transform
            for band in range(1, grid.count + 1):
                cells = grid.read(band).astype("<f8")
                empty = 0 if grid.nodata is None else int((abs(cells - grid.nodata) < 1e-5).sum())
                yield (path.name, grid.driver, number * grid.count + band - 1, grid.width, grid.height, grid.dtypes[0],
                       *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e)), empty, grid.tags().get("SUB_NAME", "-"),
                       hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for source in sorted(pathlib.Path(sys.argv[1]).rglob("*.g[st][bx]")):
        try:
            for row in rows(source):
                print(*row, sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(source.name, error, file=sys.stderr)
