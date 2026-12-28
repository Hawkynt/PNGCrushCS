"""Writes cdf*.nc with the netCDF library and gdal-*.nc with GDAL into a directory.

usage: make_fixtures.py <directory>        (needs netCDF4 and rasterio)
"""
import os
import pathlib
import sys
import warnings

import netCDF4
import numpy

os.environ["GDAL_PAM_ENABLED"] = "NO"
import rasterio
import rasterio.shutil
from rasterio.io import MemoryFile
from rasterio.transform import Affine

warnings.filterwarnings("ignore")
folder = pathlib.Path(sys.argv[1])
random = numpy.random.RandomState(628)
whole = {"i1": 8, "u1": 8, "i2": 16, "u2": 16, "i4": 32, "u4": 32, "i8": 64, "u8": 64}


def numbers(kind, shape):
    if kind in whole:
        size = int(numpy.prod(shape)) * whole[kind] // 8
        return numpy.frombuffer(random.bytes(size), kind).reshape(shape)
    return (random.standard_normal(shape) * 1000).astype(kind)


def write(name, version, kinds, shape, records):
    with netCDF4.Dataset(folder / name, "w", format=version) as f:
        f.setncattr("title", "Übersicht")
        f.createDimension("time", None if records else 3)
        f.createDimension("y", shape[0])
        f.createDimension("x", shape[1])
        for kind in kinds:
            v = f.createVariable("v_" + kind, kind, ("time", "y", "x"))
            v.setncattr("note", "x" * (kinds.index(kind) + 1))
            v.setncattr("some", numpy.array([1, 2, 3], kind))
            v.set_auto_maskandscale(False)
            v[0:3] = numbers(kind, (3, *shape))


classic = ["i1", "i2", "i4", "f4", "f8"]
write("cdf1-records.nc", "NETCDF3_CLASSIC", classic, (3, 5), True)
write("cdf2-records.nc", "NETCDF3_64BIT_OFFSET", classic, (3, 5), True)
write("cdf5-records.nc", "NETCDF3_64BIT_DATA", classic + ["u1", "u2", "u4", "i8", "u8"], (3, 5), True)
write("cdf5-fixed.nc", "NETCDF3_64BIT_DATA", ["u1", "u2", "u4", "i8", "u8"], (4, 3), False)
# A record variable that is alone goes without padding.
write("cdf1-lone-record.nc", "NETCDF3_CLASSIC", ["i1"], (3, 5), True)
write("cdf1-lone-short-record.nc", "NETCDF3_CLASSIC", ["i2"], (1, 5), True)

place = dict(transform=Affine(0.25, 0, -80, 0, -0.5, 43), crs="EPSG:4326")
for name, version, values in (
    ("gdal-byte.nc", "NC", random.randint(0, 256, (1, 6, 7)).astype("uint8")),
    ("gdal-int16.nc", "NC2", random.randint(-32768, 32768, (2, 5, 4)).astype("int16")),
    ("gdal-float32.nc", "NC", random.standard_normal((1, 5, 4)).astype("float32")),
):
    count, height, width = values.shape
    with MemoryFile() as memory:
        with memory.open(driver="GTiff", width=width, height=height, count=count, dtype=values.dtype, **place) as raster:
            raster.write(values)
        with memory.open() as raster:
            rasterio.shutil.copy(raster, folder / name, driver="netCDF", FORMAT=version, WRITE_GDAL_HISTORY="NO")
