"""Writes expected.tsv: what nibabel reads from every volume in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs nibabel)

Columns: file, width, height, depth, frames, voxel type, SHA-256 of the voxels as big-endian numbers in the order the
file has them, whether the geometry is said to be good, the first three rows of the voxel-to-RAS matrix, and TR, flip
angle, TE, TI and field of view.
"""
import hashlib
import pathlib
import sys

import nibabel
import numpy

for path in sorted((p for d in sys.argv[1:] for p in pathlib.Path(d).iterdir() if p.name.endswith((".mgh", ".mgz", ".mgh.gz"))), key=lambda p: p.name):
    data = path.read_bytes()
    if data[:2] == b"\x1f\x8b":
        import gzip
        data = gzip.decompress(data)
    image = nibabel.MGHImage.from_bytes(data)
    header = image.header
    voxels = numpy.asanyarray(image.dataobj)
    good = int.from_bytes(data[28:30], "big", signed=True) > 0
    print(path.name, *(int(v) for v in header["dims"]), voxels.dtype.newbyteorder("=").name,
          hashlib.sha256(voxels.astype(voxels.dtype.newbyteorder(">")).tobytes(order="F")).hexdigest(), int(good),
          " ".join(repr(float(v)) for v in image.affine[:3].ravel()),
          " ".join(repr(float(header[f])) for f in ("tr", "flip_angle", "te", "ti", "fov")), sep="\t")
