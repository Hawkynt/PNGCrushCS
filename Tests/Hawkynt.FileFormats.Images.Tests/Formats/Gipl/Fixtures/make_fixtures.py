"""Writes the GIPL fixtures with SimpleITK (ITK's GiplImageIO).

usage: make_fixtures.py <directory>        (needs SimpleITK and numpy)

ITK never writes the binary type (1) and SimpleITK 2.6 (ITK 5.4) fails on 32-bit whole numbers, so those files are
written by ITK as bytes of the same size and get their type and voxels patched in; ITK reads all of them, a binary
voxel one byte.
"""
import pathlib
import sys

import numpy
import SimpleITK as sitk

out = pathlib.Path(sys.argv[1])


def write(name, array, spacing, origin):
    image = sitk.GetImageFromArray(array, isVector=False)
    image.SetSpacing(spacing)
    image.SetOrigin(origin)
    sitk.WriteImage(image, str(out / name))


ramp = numpy.arange(7 * 5 * 3)
write("short.gipl", (ramp * 977 - 15000).astype(numpy.int16).reshape(3, 5, 7), (0.5, 0.75, 2.0), (-10.0, 20.5, 3.25))
write("float.gipl.gz", (numpy.sin(ramp / 4.0) * 1000).astype(numpy.float32).reshape(3, 5, 7), (1.0, 1.0, 1.5), (0.0, 0.0, 0.0))
write("uchar.gipl", (numpy.arange(9 * 4) * 7 % 256).astype(numpy.uint8).reshape(4, 9), (0.25, 0.5), (1.0, 2.0))
write("char.gipl", (numpy.arange(5 * 3) * 17 - 120).astype(numpy.int8).reshape(3, 5), (1.0, 1.0), (0.0, 0.0))
write("ushort.gipl", (numpy.arange(6 * 4 * 2) * 1361).astype(numpy.uint16).reshape(2, 4, 6), (1.0, 2.0, 3.0), (4.0, 5.0, 6.0))
write("double4d.gipl", (numpy.arange(3 * 2 * 2 * 2) / 7.0 - 1).astype(numpy.float64).reshape(2, 2, 2, 3), (1.0, 1.0, 1.0, 0.5), (0.0, 0.0, 0.0, 0.0))
write("one.gipl", numpy.array([[42]], dtype=numpy.uint8), (1.0, 1.0), (0.0, 0.0))



def patched(name, array, code):
    write(name, numpy.zeros(array.shape, numpy.uint8), (1.0,) * array.ndim, (0.0,) * array.ndim)
    data = bytearray((out / name).read_bytes()[:256])
    data[8:10] = code.to_bytes(2, "big")
    (out / name).write_bytes(bytes(data) + array.astype(array.dtype.newbyteorder(">")).tobytes())


patched("int.gipl", (numpy.arange(3 * 3 * 2) * 123457 - 1000000).astype(numpy.int32).reshape(2, 3, 3), 32)
patched("uint.gipl", (numpy.arange(4 * 2) * 536870911).astype(numpy.uint32).reshape(2, 4), 31)
patched("binary.gipl", (numpy.arange(11 * 3) % 3 == 0).astype(numpy.uint8).reshape(3, 11), 1)
