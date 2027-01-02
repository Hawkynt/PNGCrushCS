"""Writes expected.tsv: what GDAL's MRF driver decodes from each raster in a directory.

usage: capture_meta_raster_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, overview, slice, columns, rows, bands, GDAL's type, then for lossless rasters the SHA-256 of the samples, little-endian
and band by band within a pixel, and for JPEG ones the mean of every band and how many pixels are zero in all of them.
"""
import hashlib
import pathlib
import sys
import warnings

import numpy
import rasterio

warnings.filterwarnings("ignore")


def rows(path):
    text = path.read_bytes() if path.suffix == ".mrf" else b""
    slices = int(text.split(b' z="')[1].split(b'"')[0]) if b' z="' in text else 1
    for index in range(slices):
        name = str(path) if slices == 1 else f"{path}:MRF:Z{index}"
        with rasterio.open(name) as raster:
            levels = len(raster.overviews(1))
            lossy = any(name in str(raster.compression).upper() for name in ("JPEG", "JPNG")) or b">JPEG<" in text or b">JPNG<" in text
        for level in range(levels + 1):
            with rasterio.open(name, **({"overview_level": level - 1} if level else {})) as raster:
                samples = numpy.moveaxis(raster.read(), 0, -1)
            if lossy:
                zeros = int((samples == 0).all(-1).sum())
                result = [" ".join(f"{m:.4f}" for m in samples.reshape(-1, samples.shape[-1]).mean(0)), zeros]
            else:
                result = [hashlib.sha256(samples.astype(samples.dtype.newbyteorder("<")).tobytes()).hexdigest()]
            yield path.name, level, index, samples.shape[1], samples.shape[0], samples.shape[2], samples.dtype, *result


if __name__ == "__main__":
    with rasterio.Env(GDAL_PAM_ENABLED="NO"):
        for path in sorted(p for p in pathlib.Path(sys.argv[1]).iterdir() if p.suffix in {".mrf", ".tar"}):
            try:
                for row in rows(path):
                    print(*row, sep="\t")
            except rasterio.errors.RasterioIOError as error:
                print(path.name, error, file=sys.stderr)
