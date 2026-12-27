"""Writes expected.tsv: what nibabel reads from every ECAT 7 file (.v) in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs nibabel and numpy)

Columns: file, x y z frames, data type code, calibration factor, the scale factor of every frame, voxel size in mm,
and the SHA-256 of the stored numbers as little-endian doubles, x fastest, frame after frame in the order of
their matrix numbers. The stored numbers are read without nibabel's turning by patient orientation.
"""
import hashlib
import pathlib
import sys
import warnings

import numpy
from nibabel import ecat
from nibabel.volumeutils import array_from_file

warnings.simplefilter("ignore")
found = [(p, p.relative_to(d).as_posix()) for d in map(pathlib.Path, sys.argv[1:]) for p in d.rglob("*.v")]
for path, name in sorted(found, key=lambda f: f[1]):
    image = ecat.load(str(path))
    sub = image.get_subheaders()
    order = ecat.get_frame_order(image.get_mlist())
    digest = hashlib.sha256()
    scales = []
    with open(path, "rb") as stream:
        for i in sorted(order):
            stored = order[i][0]
            dtype = sub._get_data_dtype(stored).newbyteorder(">")
            raw = array_from_file(sub.get_shape(stored), dtype, stream, offset=sub._get_frame_offset(stored))
            digest.update(numpy.asarray(raw, "<f8").tobytes(order="F"))
            scales.append(repr(float(sub.subheaders[stored]["scale_factor"])))
    shape = image.shape
    print(name, " ".join(str(v) for v in shape), int(sub.subheaders[0]["data_type"]), repr(float(image.header["ecat_calibration_factor"])),
          " ".join(scales), " ".join(repr(float(v)) for v in sub.get_zooms()[:3]), digest.hexdigest(), sep="\t")
