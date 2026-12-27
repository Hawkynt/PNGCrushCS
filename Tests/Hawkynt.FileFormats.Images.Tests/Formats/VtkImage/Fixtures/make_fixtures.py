"""Writes the VTK image data fixtures with VTK's own writers.

usage: make_fixtures.py <directory>        (needs vtk and numpy)

legacy-v1.vtk is short-binary.vtk with a version 1.0 header and ASPECT_RATIO for SPACING, as old files have it;
VTK reads it.
"""
import pathlib
import sys

import numpy
import vtk
from vtk.util import numpy_support

out = pathlib.Path(sys.argv[1])


def image(dims, spacing=(1, 1, 1), origin=(0, 0, 0)):
    data = vtk.vtkImageData()
    data.SetDimensions(*dims)
    data.SetSpacing(*spacing)
    data.SetOrigin(*origin)
    return data


def array(values, name, components=1, kind=None):
    result = numpy_support.numpy_to_vtk(numpy.ascontiguousarray(values).reshape(-1, components) if components > 1 else numpy.ascontiguousarray(values).ravel(), deep=True, array_type=kind)
    result.SetName(name)
    return result


def legacy(name, data, ascii=False):
    writer = vtk.vtkStructuredPointsWriter()
    writer.SetFileName(str(out / name))
    writer.SetInputData(data)
    writer.SetHeader("made for PNGCrushCS")
    writer.SetFileTypeToASCII() if ascii else writer.SetFileTypeToBinary()
    writer.Write()


def xml(name, data, mode, compressor=None, header64=False, big=False, encode=True):
    writer = vtk.vtkXMLImageDataWriter()
    writer.SetFileName(str(out / name))
    writer.SetInputData(data)
    {"ascii": writer.SetDataModeToAscii, "binary": writer.SetDataModeToBinary, "appended": writer.SetDataModeToAppended}[mode]()
    writer.SetEncodeAppendedData(1 if encode else 0)
    {None: writer.SetCompressorTypeToNone, "zlib": writer.SetCompressorTypeToZLib, "lz4": writer.SetCompressorTypeToLZ4, "lzma": writer.SetCompressorTypeToLZMA}[compressor]()
    if compressor:
        writer.SetBlockSize(64)
    writer.SetHeaderTypeToUInt64() if header64 else writer.SetHeaderTypeToUInt32()
    writer.SetByteOrderToBigEndian() if big else writer.SetByteOrderToLittleEndian()
    writer.Write()


n = 7 * 5 * 3
ramp = numpy.arange(n)

shorts = image((7, 5, 3), (0.5, 0.75, 2.0), (-10, 20.5, 3.25))
shorts.GetPointData().SetScalars(array((ramp * 977 - 15000).astype(numpy.int16), "density"))
legacy("short-binary.vtk", shorts)
xml("short-appended-raw.vti", shorts, "appended", encode=False)
xml("short-appended-base64.vti", shorts, "appended")
xml("short-binary-zlib.vti", shorts, "binary", "zlib")
xml("short-binary-zlib-uint64.vti", shorts, "binary", "zlib", header64=True)
xml("short-appended-lz4-bigendian.vti", shorts, "appended", "lz4", big=True)
xml("short-binary-lzma.vti", shorts, "binary", "lzma")
xml("short-ascii.vti", shorts, "ascii")

floats = image((6, 4, 2), (1, 1, 1.5))
floats.GetPointData().SetScalars(array((numpy.sin(numpy.arange(48) / 4.0) * 1000).astype(numpy.float32), "wave"))
legacy("float-ascii.vtk", floats, ascii=True)
xml("float-binary.vti", floats, "binary")

rgb = image((5, 4, 1))
rgb.GetPointData().SetScalars(array((numpy.arange(60) * 13 % 256).astype(numpy.uint8), "colour", 3))
legacy("rgb-binary.vtk", rgb)
legacy("rgb-ascii.vtk", rgb, ascii=True)
xml("rgb-appended-raw.vti", rgb, "appended", encode=False)

rgba = image((3, 2, 2))
rgba.GetPointData().SetScalars(array((numpy.arange(48) * 29 % 256).astype(numpy.uint8), "rgba", 4))
legacy("rgba-binary.vtk", rgba)
xml("rgba-binary-zlib.vti", rgba, "binary", "zlib")

many = image((4, 3, 2), (2, 2, 2))
many.GetPointData().SetScalars(array((numpy.arange(24) * 2741).astype(numpy.uint16), "words"))
many.GetPointData().AddArray(array((numpy.arange(72) / 8.0 - 3).astype(numpy.float64), "flow", 3))
many.GetPointData().AddArray(array((numpy.arange(24) * 123457 - 1000000).astype(numpy.int32), "labels"))
many.GetPointData().AddArray(array((numpy.arange(24) % 3).astype(numpy.int8), "classes"))
many.GetPointData().AddArray(array((numpy.arange(24) * 99999999).astype(numpy.uint64), "big"))
legacy("many-binary.vtk", many)
xml("many-appended-base64.vti", many, "appended")

bits = image((11, 3, 1))
bit_array = vtk.vtkBitArray()
bit_array.SetName("mask")
bit_array.SetNumberOfTuples(33)
for i in range(33):
    bit_array.SetValue(i, int(i % 3 == 0))
bits.GetPointData().SetScalars(bit_array)
legacy("bit-binary.vtk", bits)
legacy("bit-ascii.vtk", bits, ascii=True)

one = image((1, 1, 1))
one.GetPointData().SetScalars(array(numpy.array([42], numpy.uint8), "one"))
legacy("one.vtk", one)

text = (out / "short-binary.vtk").read_bytes()
text = text.replace(b"# vtk DataFile Version 3.0", b"# vtk DataFile Version 1.0", 1).replace(b"SPACING", b"ASPECT_RATIO", 1)
(out / "legacy-v1.vtk").write_bytes(text)
