"""Writes expected.tsv: what GDAL's BT and ZMap drivers decode from each grid in a directory.

usage: capture_terrain_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, GDAL's type, left, right, bottom, top, number without data, SHA-256 of the cells as
little-endian doubles, top row first. GDAL gets ZMap Plus grids without the remarks RMS opens with a plus, which it takes for values.
"""
import hashlib
import pathlib
import sys
import warnings

import rasterio

warnings.filterwarnings("ignore")
EXTENSIONS = {".bt", ".dat", ".zmap"}


def row(path):
    data = path.read_bytes()
    if path.suffix != ".bt":
        data = b"".join(line for line in data.splitlines(True) if not line.startswith(b"+ "))
    with rasterio.MemoryFile(data, ext=path.suffix) as memory, memory.open() as grid:
        t = grid.transform
        cells = grid.read(1).astype("<f8")
        bounds = (t.c, t.c + t.a * grid.width, t.f + t.e * grid.height, t.f)
        return (path.name, grid.driver, grid.width, grid.height, grid.dtypes[0], *(repr(float(v)) for v in (*bounds, grid.nodata)),
                hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).rglob("*") if p.suffix.lower() in EXTENSIONS):
        try:
            print(*row(path), sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(path.name, error, file=sys.stderr)
