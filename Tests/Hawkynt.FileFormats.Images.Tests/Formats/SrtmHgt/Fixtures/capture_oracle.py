"""Writes expected.tsv: what GDAL's SRTMHGT driver decodes from every tile in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, SHA-256 of the posts as the file or the archive holds them, columns, rows, GDAL's sample type,
x origin (left), post width, y origin (top), post height, the no-data value ("" for none), and SHA-256 of the
samples GDAL decodes, little-endian, top row first.
"""
import gzip
import hashlib
import pathlib
import sys
import zipfile

import rasterio

SUFFIXES = (".hgt", ".hgts", ".swb", ".gz", ".zip")


def posts(path):
    if path.suffix == ".gz":
        return gzip.decompress(path.read_bytes())
    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as archive:
            return archive.read(archive.namelist()[0])
    return path.read_bytes()


def sha(data):
    return hashlib.sha256(data).hexdigest()


for path in sorted((p for d in sys.argv[1:] for p in pathlib.Path(d).iterdir() if p.suffix in SUFFIXES), key=lambda p: p.name):
    # The driver looks at the size of what it is given, so gzip has to be taken off for it.
    name = ("/vsigzip/" if path.suffix == ".gz" else "") + str(path.resolve())
    with rasterio.Env(GDAL_PAM_ENABLED="NO", CPL_VSIL_GZIP_WRITE_PROPERTIES="NO"), rasterio.open(name, driver="SRTMHGT") as tile:
        samples = tile.read(1)
        t = tile.transform
        print(path.name, sha(posts(path)), tile.width, tile.height, tile.dtypes[0], *(repr(float(v)) for v in (t.c, t.a, t.f, -t.e)),
              "" if tile.nodata is None else int(tile.nodata), sha(samples.astype(samples.dtype.newbyteorder("<")).tobytes()), sep="\t")
