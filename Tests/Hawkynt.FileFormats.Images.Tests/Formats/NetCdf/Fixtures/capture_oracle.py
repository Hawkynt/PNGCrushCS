"""Writes expected-rasters.tsv, what GDAL reads of every raster, and expected-values.tsv, what the netCDF library reads.

usage: capture_oracle.py <directory for the tables> <file.nc>...        (needs netCDF4 and rasterio, which brings GDAL)

expected-rasters.tsv: file, variable, columns, rows, bands, GDAL's type, no-data value, the six terms of the
geotransform or "-", SHA-256 of the values as little-endian doubles, band after band, top row first, with everything
that is no data as the NaN 7FF8000000000000.

expected-values.tsv: file, format, variable, type, dimensions with their lengths, SHA-256 of the stored values with the
high byte first, and SHA-256 of its attributes, one line each: name, type, and the bytes in hex, of a text
without zeros, which netCDF4 drops.
The lines with a variable of "-" have the attributes of the file.
"""
import hashlib
import os
import pathlib
import sys
import warnings

import netCDF4
import numpy

os.environ["GDAL_PAM_ENABLED"] = "NO"  # no .aux.xml beside the files
import rasterio

warnings.filterwarnings("ignore")
codes = {"i1": 1, "S1": 2, "i2": 3, "i4": 4, "f4": 5, "f8": 6, "u1": 7, "u2": 8, "u4": 9, "i8": 10, "u8": 11}


def code(dtype):
    return codes[numpy.dtype(dtype).str[1:]]


def attributes(owner):
    lines = []
    for name in owner.ncattrs():
        value = owner.getncattr(name, encoding="latin-1")
        if isinstance(value, str):
            lines.append(f"{name}\t2\t{value.encode('latin-1').hex()}")
        else:
            value = numpy.atleast_1d(value)
            lines.append(f"{name}\t{code(value.dtype)}\t{value.astype(value.dtype.newbyteorder('>')).tobytes().hex()}")
    return hashlib.sha256("\n".join(lines).encode("utf-8")).hexdigest()


target = pathlib.Path(sys.argv[1])
rasters = open(target / "expected-rasters.tsv", "w", newline="\n")
stored = open(target / "expected-values.tsv", "w", newline="\n")
for path in sorted(map(pathlib.Path, sys.argv[2:]), key=lambda p: p.name):
    try:
        f = netCDF4.Dataset(path)
    except OSError as e:
        print(path.name, e, file=sys.stderr)
        continue
    if f.data_model.startswith("NETCDF4"):
        f.close()
        continue
    print(path.name, f.data_model, "-", "-", "-", "-", attributes(f), sep="\t", file=stored)
    names = []
    for name, v in f.variables.items():
        v.set_auto_maskandscale(False)
        v.set_auto_chartostring(False)
        values = numpy.asarray(v[...])
        shape = " ".join(f"{d}={n}" for d, n in zip(v.dimensions, v.shape)) or "-"
        raw = values.astype(values.dtype.newbyteorder(">")).tobytes()
        print(path.name, f.data_model, name, code(v.dtype), shape, hashlib.sha256(raw).hexdigest(), attributes(v), sep="\t", file=stored)
        if v.ndim >= 2 and 0 not in v.shape:
            names.append(name)
    f.close()
    for name in names:
        try:
            # GDAL takes a turn off longitudes above 180 when they are the raster itself; the stored numbers are wanted.
            with rasterio.Env(GDAL_NETCDF_CENTERLONG_180="NO"), rasterio.open(f'netcdf:"{path}":{name}') as r:
                values = r.read()
            with rasterio.open(f'netcdf:"{path}":{name}') as r:
                gap = numpy.zeros(values.shape, bool)
                if r.nodata is not None and not numpy.isnan(r.nodata):
                    gap = values == (numpy.float32(r.nodata) if values.dtype == numpy.float32 else r.nodata)
                values = values.astype("<f8")
                values[gap | numpy.isnan(values)] = float("nan")
                terms = r.transform.to_gdal()
                place = "-" if terms == (0, 1, 0, 0, 0, 1) else " ".join(repr(float(v)) for v in terms)
                print(path.name, name, r.width, r.height, r.count, r.dtypes[0], r.nodata, place, hashlib.sha256(values.tobytes()).hexdigest(), sep="\t", file=rasters)
        except Exception as e:
            print(path.name, name, "GDAL:", e, file=sys.stderr)
