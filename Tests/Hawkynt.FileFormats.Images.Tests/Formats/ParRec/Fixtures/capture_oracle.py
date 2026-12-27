"""Writes expected.tsv: what nibabel reads from every PAR file in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs nibabel and numpy)

The fixtures are nibabel's own test files (MIT, nibabel/tests/data). phantom_varscale.PAR and phantom_truncated.PAR
describe the voxels of phantom_EPI_asc_CLEAR_2_1.REC, which nibabel ships three times under three names; it is
committed once. Columns: file, version, shape, the sorted slice indices, the DV slope and intercept and the FP
slope and intercept of every sorted slice, the voxel sizes, and the SHA-256 of the stored numbers as
little-endian doubles in nibabel's order (x fastest, then y, the sorted slices), or "-" without a REC file.
"""
import hashlib
import pathlib
import shutil
import sys
import tempfile
import warnings

import numpy
from nibabel import parrec

warnings.simplefilter("ignore")
SHARED = {"phantom_varscale.PAR": "phantom_EPI_asc_CLEAR_2_1.REC", "phantom_truncated.PAR": "phantom_EPI_asc_CLEAR_2_1.REC"}


def numbers(values):
    return " ".join(repr(float(v)) for v in numpy.ravel(values, order="F"))


found = [(p, p.relative_to(d).as_posix()) for d in map(pathlib.Path, sys.argv[1:]) for p in d.rglob("*") if p.suffix.lower() == ".par"]
for path, name in sorted(found, key=lambda f: f[1]):
    with open(path, encoding="latin-1") as stream:
        header = parrec.PARRECHeader.from_fileobj(stream, permit_truncated=True)
    version = parrec._split_header(open(path, encoding="latin-1"))[0]
    rec = next((path.with_suffix(s) for s in (".REC", ".rec") if path.with_suffix(s).exists()), None)
    if rec is None and path.name in SHARED and (path.parent / SHARED[path.name]).exists():
        rec = path.parent / SHARED[path.name]
    digest = "-"
    if rec is not None:
        with tempfile.TemporaryDirectory() as scratch:
            par_copy = pathlib.Path(scratch) / "image.PAR"
            shutil.copy(path, par_copy)
            shutil.copy(rec, pathlib.Path(scratch) / "image.REC")
            image = parrec.load(str(par_copy), permit_truncated=True)
            raw = image.dataobj.get_unscaled()
            digest = hashlib.sha256(numpy.asarray(raw, "<f8").tobytes(order="F")).hexdigest()
    dv = header.get_data_scaling("dv")
    fp = header.get_data_scaling("fp")
    print(name, version, " ".join(str(v) for v in header.get_data_shape()), " ".join(str(v) for v in header.get_sorted_slice_indices()),
          numbers(dv[0]), numbers(dv[1]), numbers(fp[0]), numbers(fp[1]), numbers(header.get_zooms()), digest, sep="\t")
