"""Writes expected.tsv: what GDAL's GXF, GRASS ASCII and SIGDEM drivers decode from each grid in a directory.

usage: capture_exchange_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, driver, columns, rows, number without data, the six numbers of the geotransform, SHA-256 of the cells as
little-endian doubles, top row first, with not-a-number for cells without data and no negative zero.

GDAL gets GXF grids whose rows run up or down with another #SENSE, and the result is turned here; it gets no lines that open
with $. It does not apply #TRANSFORM to plain numbers nor the multiplier of GRASS: both are applied here.
"""
import hashlib
import os
import pathlib
import re
import sys
import warnings

import numpy
import rasterio

os.environ["GXF_DATATYPE"] = "Float64"
warnings.filterwarnings("ignore")
DRIVERS = {".gxf": "GXF", ".asc": "GRASSASCIIGrid", ".txt": "GRASSASCIIGrid", ".sigdem": "SIGDEM"}
PROJECTION = 'LOCAL_CS["Unknown",UNIT["Meter",1.0]]'


def after(label, data):
    """The first field of the line behind a label of a GXF grid, or None."""
    found = re.search(rb"(?im)^" + label + rb"[^\r\n]*\r?\n[ \t]*([^\s,]+)(?:[ \t]*[ ,][ \t]*([^\s,]+))?", data.split(b"#GRID")[0])
    return found and found.groups()


def decode(path):
    """Driver, number without data, geotransform and cells."""
    data = path.read_bytes()
    turn = scale = None
    if path.suffix == ".gxf":
        head, label, body = data.partition(b"#GRID")
        body = b"".join(line for line in body.splitlines(True) if not line.startswith(b"$"))
        sense = after(b"#SENS", data)
        if sense and int(sense[0]) in (-1, 2, -3, 4):
            # The same first corner with rows that run from side to side, in a grid turned over its diagonal.
            turn = int(sense[0])
            head = re.sub(rb"(?im)^(#SENS[^\r\n]*\r?\n\s*)\S+", rb"\g<1>-2", head)
        data = head + label + body
        packed = after(b"#GTYP", data)
        if not packed or int(packed[0]) == 0:
            scale = after(b"#TRAN", data)
    folder = rasterio.MemoryFile(data, dirname="grid", filename="a" + path.suffix)
    with folder, rasterio.MemoryFile(PROJECTION.encode(), dirname="grid", filename="a.prj"), rasterio.open(folder.name, driver=DRIVERS[path.suffix]) as grid:
        cells = grid.read(1).astype("<f8")
        empty, driver, place = grid.nodata, grid.driver, grid.transform
    if empty is None and driver == "GXF":
        empty = -1e12
    if empty is not None:
        # GDAL rounds a null outside 32 bits to single precision, but not the cells.
        cells[cells.astype('<f4') == numpy.float32(empty) if abs(empty) > 2**31 else cells == empty] = numpy.nan
    if scale:
        cells = cells * float(scale[0]) + float(scale[1] or 0)
    if turn:
        # Rows that run up begin below, those of the lower corners and the right side come last.
        cells = {-1: cells.T[::-1], 2: cells.T, -3: cells.T[:, ::-1], 4: cells.T[::-1, ::-1]}[turn]
    factor = re.search(rb"(?im)^multiplier:\s*(\S+)", data) if path.suffix in (".asc", ".txt") else None
    if factor:
        cells = cells * float(factor[1])
    return driver, empty, place, cells + 0.0


def row(path):
    driver, empty, place, cells = decode(path)
    cells = numpy.ascontiguousarray(cells).astype("<f8")
    cells[numpy.isnan(cells)] = numpy.nan
    return (path.name, driver, cells.shape[1], cells.shape[0], repr(float("nan") if empty is None else float(empty)), *(repr(float(v)) for v in place[:6]),
            hashlib.sha256(cells.tobytes()).hexdigest())


if __name__ == "__main__":
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).rglob("*") if p.suffix.lower() in DRIVERS and p.name != "README.txt"):
        try:
            print(*row(path), sep="\t")
        except rasterio.errors.RasterioIOError as error:
            print(path.name, error, file=sys.stderr)
