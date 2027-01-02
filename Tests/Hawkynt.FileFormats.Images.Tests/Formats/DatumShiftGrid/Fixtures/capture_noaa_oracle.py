"""Writes expected-noaa.tsv: what GDAL's LOSLAS and NOAA_B drivers decode from each grid in a directory.

usage: capture_noaa_oracle.py <directory> > expected-noaa.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, GDAL's type, west edge, cell width, north edge, cell height,
SHA-256 of the cells as little-endian doubles, top row first.

GDAL knows the layout of VERTCON 2, but neither its extension nor its name for the program, and no .b grid of heights. It
gets such files with the name NADGRD under .los, and as whole numbers of 16 bits.
"""
import hashlib
import pathlib
import sys
import tempfile
import warnings

import rasterio

warnings.filterwarnings("ignore")
EXTENSIONS = {".los", ".las", ".geo", ".94", ".b"}


def row(path):
    data = path.read_bytes()
    with tempfile.TemporaryDirectory() as folder:
        source = path
        if path.suffix == ".94":
            source = pathlib.Path(folder, "grid.los")
            source.write_bytes(data[:56] + b"NADGRD  " + data[64:])
        elif path.suffix == ".b" and data[44:48] == b"\xff" * 4:
            source = pathlib.Path(folder, "grid.b")
            source.write_bytes(data[:44] + (2).to_bytes(4, "big" if data[3] else "little") + data[48:])
        with rasterio.open(source) as grid:
            t = grid.transform
            cells = grid.read(1).astype("<f8")
            return (path.name, grid.driver, grid.width, grid.height, grid.dtypes[0], *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e)),
                    hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).rglob("*") if p.suffix.lower() in EXTENSIONS):
        try:
            print(*row(path), sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(path.name, error, file=sys.stderr)
