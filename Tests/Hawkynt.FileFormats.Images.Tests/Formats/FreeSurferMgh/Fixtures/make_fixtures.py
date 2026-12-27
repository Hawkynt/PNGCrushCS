"""Makes the volumes in this folder that nibabel writes: one a voxel type, and one with an embedded colour table.

usage: make_fixtures.py <directory>        (needs nibabel)
"""
import gzip
import pathlib
import struct
import sys

import nibabel
import numpy

target = pathlib.Path(sys.argv[1])
AFFINE = numpy.array([[-1.5, 0, 0.25, 12], [0, 0.5, 2, -7], [0, -1.25, 0.5, 30], [0, 0, 0, 1]])


def save(name, voxels, **fields):
    image = nibabel.MGHImage(voxels, AFFINE)
    for field, value in fields.items():
        image.header[field] = value
    data = image.to_bytes()
    if name.endswith(".mgz"):
        data = gzip.compress(data, 9, mtime=0)
    (target / name).write_bytes(data)
    return data


rows = numpy.arange(7 * 5 * 3 * 2).reshape((7, 5, 3, 2), order="F")
save("uchar.mgh", (rows[..., 0] * 37 % 256).astype("u1"))
save("short.mgz", (rows * 311 - 32768).astype("i2"), dof=5, tr=2300, flip_angle=0.125, te=2.5, ti=900, fov=256)
save("ushort.mgh", (rows[..., 0] * 640).astype("u2"))
save("int.mgz", (rows[..., 0] * 20000003 - 1000000000).astype("i4"))
save("float.mgh", numpy.where(rows % 11 == 10, numpy.nan, rows / 8 - 3).astype("f4"))

# A label volume whose footer has a colour table (tag 1, version 2) between a command line and another, which
# nibabel neither writes nor looks at; the voxels before it are nibabel's.
labels = save("labels.mgh", (rows[..., 0] % 3 * 1000).astype("i4"))


def text(value):
    return struct.pack(">i", len(value) + 1) + value + b"\0"


def command(value):
    return struct.pack(">iq", 3, len(value) + 1) + value + b"\0"


entries = [(0, b"Unknown", 0, 0, 0, 0), (1000, b"ctx-lh-unknown", 25, 5, 25, 0), (2000, b"ctx-rh-unknown", 25, 5, 25, 55)]
table = struct.pack(">ii", 1, -2) + struct.pack(">i", 2001) + text(b"made-up.txt") + struct.pack(">i", len(entries))
for index, name, *colour in entries:
    table += struct.pack(">i", index) + text(name) + struct.pack(">4i", *colour)
(target / "labels.mgh").write_bytes(labels + command(b"first --step") + table + command(b"second --step"))
