"""Writes expected-values.tsv, what libhdf5 reads, and expected-rasters.tsv, what GDAL makes of the rasters.

capture_oracle.py folder [more files]
"""
import hashlib
import pathlib
import sys
import warnings

import h5py
import numpy as np
import rasterio
from h5py import h5a, h5s, h5t

warnings.filterwarnings("ignore")
folder = pathlib.Path(sys.argv[1])
files = sorted(p for p in folder.iterdir() if p.suffix in (".h5", ".nc")) + [pathlib.Path(p) for p in sys.argv[2:]]


def digest(data):
    return hashlib.sha256(data).hexdigest()


def moves(kind):
    """Whether values of a type say where something is, which another reader has no use for."""
    group = kind.get_class()
    if group == h5t.COMPOUND:
        return any(moves(kind.get_member_type(i)) for i in range(kind.get_nmembers()))
    if group == h5t.ARRAY:
        return moves(kind.get_super())
    return group in (h5t.VLEN, h5t.REFERENCE) or group == h5t.STRING and kind.is_variable_str()


def value(owner, read):
    """The size and the digest of the bytes as they are stored."""
    space, kind = owner.get_space(), owner.get_type()
    if space.get_simple_extent_type() == h5s.NULL:
        return "null", "-"
    if moves(kind):
        return " ".join(map(str, space.shape)) or "one", "-"
    data = np.zeros(space.shape, f"V{kind.get_size()}")
    if data.size:
        read(data, kind)
    return " ".join(map(str, space.shape)) or "one", digest(data.tobytes())


def values(path):
    with h5py.File(path, "r") as f:
        paths = ["/"]
        f.visit(lambda name: paths.append("/" + name))
        for name in sorted(paths):
            item = f[name]
            if isinstance(item, h5py.Dataset):
                yield path.name, name, *value(item.id, lambda data, kind: item.id.read(h5s.ALL, h5s.ALL, data, mtype=kind))
            else:
                yield path.name, name, type(item).__name__, "-"
            for index in range(h5a.get_num_attrs(item.id)):
                attribute = h5a.open(item.id, index=index)
                yield path.name, name + "@" + attribute.name.decode(), *value(attribute, lambda data, kind: attribute.read(data, mtype=kind))


def rasters(path):
    with h5py.File(path, "r") as f:
        found = []
        f.visititems(lambda name, item: found.append((name, item.ndim, dict(item.attrs).get("INTERLACE_MODE"))) if isinstance(item, h5py.Dataset) and item.size else None)
        netcdf = "_NCProperties" in f.attrs or any("_Netcdf4Dimid" in f[n].attrs or b"This is a netCDF dimension" in bytes(f[n].attrs.get("NAME", b"")) for n, *_ in found)
    for name, rank, mode in found:
        # GDAL has one band of what has four dimensions in an HDF5 file, and never colours.
        if rank < 2 or not netcdf and rank > 3 or mode in (b"INTERLACE_PIXEL", "INTERLACE_PIXEL"):
            continue
        uri = f'NETCDF:"{path}":{"/" if "/" in name else ""}{name}' if netcdf else f'HDF5:"{path}"://{name.replace(" ", "_")}'
        try:
            source = rasterio.open(uri)
            bands = [source.read(i + 1) for i in range(source.count)]
        except rasterio.errors.RasterioError:
            continue
        with source:
            place = source.transform.to_gdal()
            numbers = np.array(bands, np.float64)
            numbers[np.isnan(numbers)] = np.nan
            yield (path.name, "netCDF" if netcdf else "HDF5", "/" + name, source.width, source.height, source.count, repr(source.nodata),
                   "-" if tuple(place) == (0, 1, 0, 0, 0, 1) else " ".join(map(repr, map(float, place))), digest(numbers.tobytes()))


for name, rows in ("expected-values.tsv", values), ("expected-rasters.tsv", rasters):
    lines = ["\t".join(map(str, row)) for path in files for row in rows(path)]
    (folder / name).write_text("\n".join(lines) + "\n", encoding="utf-8")
