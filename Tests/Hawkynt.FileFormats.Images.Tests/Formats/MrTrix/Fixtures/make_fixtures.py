"""Writes the MRtrix fixtures: volumes made with numpy and nibabel, converted to every variant by mrconvert.

usage: make_fixtures.py <mrconvert> <directory>        (needs nibabel and numpy)

mrconvert 3.0.8 wrote every file; the command history MRtrix adds is cut down to "mrconvert" and padded with
blanks, which MRtrix strips, so no path of this machine is kept and the data stays where the header says.
"""
import gzip
import pathlib
import subprocess
import sys
import tempfile

import nibabel
import numpy

mrconvert, out = sys.argv[1], pathlib.Path(sys.argv[2])
scratch = pathlib.Path(tempfile.mkdtemp())


def nifti(name, array, zooms=None):
    image = nibabel.Nifti1Image(array, numpy.diag([*(zooms or (1.0, 1.0, 1.0)), 1.0]))
    path = scratch / (name + ".nii")
    nibabel.save(image, str(path))
    return path


def convert(source, name, *options):
    target = out / name
    subprocess.run([mrconvert, "-quiet", "-force", *options, str(source), str(target)], check=True)
    return target


shape = (7, 5, 3)
ramp = numpy.arange(numpy.prod(shape)).reshape(shape, order="F")
floats = nifti("floats", (numpy.sin(ramp / 3.0) * 100).astype(numpy.float32), (1.25, 1.5, 2.0))
words = nifti("words", (ramp * 619).astype(numpy.uint16))
shorts = nifti("shorts", (ramp * 619 - 30000).astype(numpy.int16))
small = nifti("small", (ramp % 120 - 60).astype(numpy.int8))
bytes_ = nifti("bytes", (ramp * 3 % 256).astype(numpy.uint8))
ints = nifti("ints", (ramp * 1234567 - 50000000).astype(numpy.int32))
mask = nifti("mask", (ramp % 3 == 0).astype(numpy.uint8))
complex_ = nifti("complex", (numpy.cos(ramp / 5.0) + 1j * numpy.sin(ramp / 7.0)).astype(numpy.complex64))

convert(floats, "float32le.mif")
convert(words, "uint16le-negative.mif", "-strides", "-1,-2,3")
convert(words, "uint16be-permuted.mif", "-datatype", "uint16be", "-strides", "2,3,1")
convert(shorts, "int16be.mif", "-datatype", "int16be")
convert(small, "int8.mif", "-datatype", "int8")
convert(bytes_, "uint8.mif.gz", "-datatype", "uint8")
convert(ints, "int32be.mif", "-datatype", "int32be")
convert(ints, "uint32le.mif", "-datatype", "uint32le")
convert(words, "int64le.mif", "-datatype", "int64le")
convert(words, "uint64be.mif", "-datatype", "uint64be")
convert(floats, "float64be.mif", "-datatype", "float64be")
convert(complex_, "cfloat32le.mif", "-datatype", "cfloat32le")
convert(complex_, "cfloat64be.mif", "-datatype", "cfloat64be")
convert(mask, "bit.mif", "-datatype", "bit")
convert(shorts, "scaled.mif", "-datatype", "int16le", "-scaling", "2.5,0.5")
convert(words, "detached.mih", "-datatype", "uint16le")

# A 4-D diffusion volume with its gradient table.
dwi_shape = (4, 3, 2, 5)
dwi = nifti("dwi", (numpy.arange(numpy.prod(dwi_shape)).reshape(dwi_shape, order="F") * 7.5).astype(numpy.float32), (2.0, 2.0, 2.5))
grad = scratch / "grad.txt"
grad.write_text("0 0 0 0\n1 0 0 1000\n0 1 0 1000\n0 0 1 1000\n0.707107 0.707107 0 2000\n")
convert(dwi, "dwi.mif", "-grad", str(grad))

for path in out.iterdir():
    if path.name.endswith((".mif", ".mih", ".mif.gz")):
        packed = path.name.endswith(".gz")
        text = gzip.decompress(path.read_bytes()) if packed else path.read_bytes()
        # The history names this machine's paths; it becomes a line of the same length, so nothing moves.
        lines = text.split(b"\n")
        for n, line in enumerate(lines):
            if line.startswith(b"command_history:"):
                lines[n] = b"command_history: mrconvert".ljust(len(line))
            if line == b"END":
                break
        text = b"\n".join(lines)
        path.write_bytes(gzip.compress(text, mtime=0) if packed else text)
