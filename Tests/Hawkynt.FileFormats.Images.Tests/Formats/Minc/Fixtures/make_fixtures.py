"""Writes the MINC fixtures v1-*.mnc and v2-*.mnc with minc-tools 2.3 (libminc 2.4), and copies libminc-*.mnc.

usage: make_fixtures.py <directory of the tools> <directory of files libminc's tests wrote> <directory>        (needs h5py and numpy)

libminc-record, -label, -levels and -complex are what libminc's minc2-record-test, minc2-label-test, minc2-hyper-test and
minc2-full-test leave behind (tst-rec, tst-label, tst-hyper-m and cmpltest). The other fixtures are nibabel's test files.
User and host, which the library notes down, are overwritten.
"""

import getpass
import os
import pathlib
import shutil
import socket
import subprocess
import sys

import h5py
import numpy

tools, tests, target = (pathlib.Path(p).resolve() for p in sys.argv[1:4])
os.chdir(target)
random = numpy.random.default_rng(1)
COUNT = 2 * 3 * 5 * 7 * 3
RAW = {
    "bytes": random.integers(0, 256, COUNT, "u1"),
    "shorts": random.integers(-3000, 3000, COUNT, "<i2"),
    "words": random.integers(0, 65536, COUNT, "<u2"),
    "longs": random.integers(-2 ** 31, 2 ** 31, COUNT, "<i4"),
    "floats": random.random(COUNT, "<f4") * 7 - 3,
}


def run(tool, *arguments, raw=None):
    """The tools note down how they were called, so they are called by their bare names."""
    subprocess.run([tool, *arguments], executable=str(tools / tool), check=True, input=None if raw is None else RAW[raw].tobytes(), stdout=subprocess.DEVNULL)


def raw(name, kind, options, sizes):
    run("rawtominc", *(["-2"] if name.startswith("v2") else []), "-clobber", *options.split(), name, *sizes.split(), raw=kind)


OBLIQUE = "-xstep -1.5 -ystep 2 -zstep 3 -xstart 4 -ystart -5 -zstart 6 -xdircos 0.6 0.8 0 -ydircos -0.8 0.6 0 -zdircos 0 0 2"
raw("v1-vector.mnc", "bytes", "-byte -unsigned -vector 3", "3 5 7")
raw("v2-vector.mnc", "bytes", "-byte -unsigned -vector 3", "3 5 7")
raw("v1-oblique.mnc", "shorts", "-short -signed -scan_range " + OBLIQUE, "3 5 7")
raw("v2-coronal.mnc", "shorts", "-short -signed -scan_range -coronal -oshort -ounsigned", "3 5 7")
raw("v1-sagittal.mnc", "bytes", "-byte -unsigned -sagittal -range 20 200 -real_range -1 3", "3 5 7")
raw("v1-float.mnc", "floats", "-float -ofloat -time", "2 3 5 7")
raw("v2-double.mnc", "floats", "-float -odouble", "3 5 7")
raw("v1-int.mnc", "longs", "-int -oint -signed", "3 5 7")
raw("v2-uint.mnc", "words", "-short -unsigned -oint -ounsigned", "3 5 7")
raw("v1-sbyte.mnc", "bytes", "-byte -signed -real_range -1 1", "3 5 7")
run("mincconvert", "-2", "-clobber", "-compress", "4", "-chunk", "4", "v1-oblique.mnc", "v2-oblique-chunked.mnc")
run("mincconcat", "-clobber", "-quiet", "-nocheck_dimensions", "-concat_dimension", "time", "-coordlist", "0,1.5,7", *["v1-oblique.mnc"] * 3, "v1-irregular.mnc")
run("mincconvert", "-2", "-clobber", "v1-irregular.mnc", "v2-irregular.mnc")
for source, name in (("tst-rec", "record"), ("tst-label", "label"), ("tst-hyper-m", "levels"), ("cmpltest", "complex")):
    shutil.copy(next(tests.rglob(source + ".mnc")), "libminc-%s.mnc" % name)

for path in target.glob("v1-*.mnc"):
    data = path.read_bytes()
    for word in sorted({getpass.getuser(), socket.gethostname()}, key=len, reverse=True):
        data = data.replace(word.encode(), b"x" * len(word))
    path.write_bytes(data)

# HDF5 has checksums over its attributes, so its library has to write them.
for path in [*target.glob("v2-*.mnc"), *target.glob("libminc-*.mnc")]:
    with h5py.File(path, "r+") as file:
        ident = h5py.h5a.open(file["minc-2.0"].id, b"ident")
        value = numpy.zeros((), ident.dtype)
        ident.read(value)
        user, host, rest = value[()].split(b":", 2)
        ident.write(numpy.array(b"x" * len(user) + b":" + b"x" * len(host) + b":" + rest, ident.dtype))
