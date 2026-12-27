"""Writes expected.tsv: what MRtrix3 reads from every MRtrix image in the given directories.

usage: capture_oracle.py <mrconvert> <directory>... > expected.tsv        (needs nibabel and numpy; mrinfo beside mrconvert)

mrinfo gives the header as MRtrix understands it; mrconvert writes the voxels as NIfTI, x fastest, which nibabel only
unpacks. Columns: file, sizes, datatype, strides, voxel sizes, intensity offset and scale, SHA-256 of the stored
numbers (before scaling) as little-endian doubles with x fastest, a complex number as its real and imaginary part,
and the dw_scheme rows joined by ';'.
"""
import hashlib
import json
import os
import pathlib
import subprocess
import sys
import tempfile

import nibabel
import numpy

mrconvert = sys.argv[1]
mrinfo = os.path.join(os.path.dirname(mrconvert), "mrinfo")
# MRtrix turns axes on loading until the transform is near the identity; the reader keeps them as stored.
AS_STORED = ["-config", "RealignTransform", "false"]
scratch = pathlib.Path(tempfile.mkdtemp())

# Folders are searched through; a file is named by its path below the folder it was found in.
found = [(p, p.relative_to(d).as_posix()) for d in map(pathlib.Path, sys.argv[2:]) for p in d.rglob("*") if p.name.endswith((".mif", ".mih", ".mif.gz"))]
for path, name in sorted(found, key=lambda f: f[1]):
    info_path = scratch / "info.json"
    if subprocess.run([mrinfo, "-quiet", "-force", *AS_STORED, str(path), "-json_all", str(info_path)]).returncode != 0:
        print("mrinfo refuses", name, file=sys.stderr)
        continue
    info = json.loads(info_path.read_text())
    axes = len(info["size"])
    converted = scratch / "converted.nii"
    if subprocess.run([mrconvert, "-quiet", "-force", *AS_STORED, "-strides", ",".join(str(n + 1) for n in range(axes)), str(path), str(converted)]).returncode != 0:
        print("mrconvert refuses", name, file=sys.stderr)
        continue
    voxels = numpy.asanyarray(nibabel.load(str(converted)).dataobj.get_unscaled())
    # mrconvert turns -0.0 into 0.0; adding 0.0 does the same to what the test reads.
    numbers = voxels.astype(numpy.complex128 if numpy.iscomplexobj(voxels) else numpy.float64) + 0.0
    digest = hashlib.sha256(numbers.astype(numbers.dtype.newbyteorder("<")).tobytes(order="F")).hexdigest()
    scheme = (info["keyval"] or {}).get("dw_scheme", "")
    if isinstance(scheme, list) and scheme and not isinstance(scheme[0], list):
        scheme = [scheme]
    print(name, " ".join(str(v) for v in info["size"]), info["datatype"], " ".join(str(v) for v in info["strides"]),
          " ".join("nan" if v is None else repr(float(v)) for v in info["spacing"]), repr(float(info["intensity_offset"])), repr(float(info["intensity_scale"])),
          digest, scheme.replace("\n", ";") if isinstance(scheme, str) else ";".join(",".join(str(v) for v in row) for row in scheme), sep="\t")
