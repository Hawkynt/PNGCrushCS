"""Writes expected.tsv: what ecCodes and GDAL read of every GRIB file of the given directories.

usage: capture_oracle.py <expected.tsv> <directory>...        (needs eccodes, numpy and rasterio)

Columns: name, field, edition, width, height, packing, number of points, how many have no value, SHA-256 of all values in
stored order as little-endian singles (0 where there is none), parameter, centre, reference time, SHA-256 of the values
as a picture with the northernmost row first, whether GDAL drew the same picture, and GDAL's geotransform. "-" stands for
what neither says: rows of different length are no picture for them, and where points run from east to west GDAL puts the
picture to the east of the grid. Where GDAL draws something else, a line on stderr
says so; it cannot unpack the second-order packing of GRIB 1.
"""

import hashlib
import os
import pathlib
import sys
import warnings

import eccodes
import numpy
import rasterio

warnings.filterwarnings("ignore")
MISSING = 1e300

# Otherwise GDAL turns kelvins into degrees Celsius.
os.environ["GRIB_NORMALIZE_UNITS"] = "NO"
table = open(sys.argv[1], "w", encoding="ascii", newline="\n")


def digest(values):
    return hashlib.sha256(numpy.nan_to_num(values.astype("<f4") + 0.0, nan=0.0).tobytes()).hexdigest()


def get(message, key, kind=None):
    try:
        return eccodes.codes_get(message, key, kind)
    except eccodes.CodesInternalError:
        return None


def picture(message, values, width, height):
    west, north, by_column, turns = (get(message, key) or 0 for key in ("iScansNegatively", "jScansPositively", "jPointsAreConsecutive", "alternativeRowScanning"))
    grid = values.reshape((width, height) if by_column else (height, width)).copy()
    if turns:
        grid[1::2] = grid[1::2, ::-1]
    if by_column:
        grid = grid.T
    return grid[::-1 if north else 1, ::-1 if west else 1]


def drawn(source, band, grid):
    values = source.read(band).astype("f8")
    if source.nodatavals[band - 1] is not None:
        values[values == source.nodatavals[band - 1]] = numpy.nan
    return values.shape == grid.shape and numpy.array_equal(numpy.isnan(values), numpy.isnan(grid)) and numpy.allclose(values, grid, rtol=1e-6, equal_nan=True)


for path in sorted(p for directory in sys.argv[2:] for p in pathlib.Path(directory).iterdir() if ".gr" in p.name):
    try:
        source = rasterio.open(path)
    except rasterio.errors.RasterioError:
        source = None
    (eccodes.codes_grib_multi_support_on if "subgrids" in path.name or "two_bands" in path.name else eccodes.codes_grib_multi_support_off)()
    with open(path, "rb") as file:
        index = 0
        while (message := eccodes.codes_grib_new_from_file(file)) is not None:
            edition, points = get(message, "edition"), get(message, "numberOfPoints")
            width, height = get(message, "Ni") or get(message, "Nx"), get(message, "Nj") or get(message, "Ny")
            eccodes.codes_set(message, "missingValue", MISSING)
            values = eccodes.codes_get_values(message)
            values = numpy.where(values == MISSING, numpy.nan, values)
            if "zero_decimal_scaled" in path.name:
                # ecCodes leaves out the decimal scale where all values are equal.
                values = source.read(index + 1).astype("f8").ravel()
            parameter = (get(message, "table2Version"), get(message, "indicatorOfParameter")) if edition == 1 else tuple(get(message, k) for k in ("discipline", "parameterCategory", "parameterNumber"))
            time = f"{get(message, 'dataDate'):08d}{get(message, 'hour'):02d}{get(message, 'minute'):02d}"
            grid = picture(message, values, width, height) if width and height and width * height == len(values) else None
            same = grid is not None and source is not None and index < source.count and drawn(source, index + 1, grid)
            if grid is not None and not same:
                print(f"{path.name}:{index} is {'not opened' if source is None else 'drawn differently'} by GDAL", file=sys.stderr)
            place = " ".join(repr(v) for v in source.transform.to_gdal()) if grid is not None and source is not None and not source.transform.is_identity and not get(message, "iScansNegatively") else "-"
            print(path.name, index, edition, width if grid is not None else "-", height or "-", get(message, "packingType"), len(values), int(numpy.isnan(values).sum()), digest(values),
                  ".".join(map(str, parameter)), get(message, "centre", int), time, "-" if grid is None else digest(grid), "gdal" if same else "-", place, sep="\t", file=table)
            eccodes.codes_release(message)
            index += 1
