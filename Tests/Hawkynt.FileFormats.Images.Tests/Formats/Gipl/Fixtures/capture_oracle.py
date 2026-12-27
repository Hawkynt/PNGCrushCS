"""Writes expected.tsv: what SimpleITK reads from every GIPL file in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs SimpleITK and numpy)

Columns: file, size (x y z t, missing ones 1), pixel type, SHA-256 of the voxels as big-endian numbers with x
fastest, spacing and origin as SimpleITK has them.
"""
import hashlib
import pathlib
import sys

import numpy
import SimpleITK as sitk

# ITK 5.4 refuses 32-bit whole numbers ("Pixel Type Unknown"); such files get no line.
for path in sorted((p for d in sys.argv[1:] for p in pathlib.Path(d).iterdir() if p.name.endswith((".gipl", ".gipl.gz"))), key=lambda p: p.name):
    try:
        image = sitk.ReadImage(str(path))
    except RuntimeError:
        continue
    voxels = sitk.GetArrayFromImage(image)
    size = list(image.GetSize()) + [1] * (4 - image.GetDimension())
    print(path.name, *size, voxels.dtype.name,
          hashlib.sha256(voxels.astype(voxels.dtype.newbyteorder(">")).tobytes()).hexdigest(),
          " ".join(repr(float(v)) for v in image.GetSpacing()),
          " ".join(repr(float(v)) for v in image.GetOrigin()), sep="\t")
