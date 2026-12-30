"""Writes expected.tsv: what VTK reads from every .vtk and .vti file in the given directories.

usage: capture_oracle.py <directory>... > expected.tsv        (needs vtk and numpy)

Columns: file, dimensions, spacing, origin, and every point data array as name:type:components:SHA-256 of its
numbers as little-endian doubles, tuple after tuple with x fastest, sorted by name and joined by ';'.
"""
import hashlib
import pathlib
import sys

import numpy
import vtk
from vtk.util import numpy_support

vtk.vtkObject.GlobalWarningDisplayOff()
found = [(p, p.relative_to(d).as_posix()) for d in map(pathlib.Path, sys.argv[1:]) for p in d.rglob("*") if p.suffix.lower() in (".vtk", ".vti")]
for path, name in sorted(found, key=lambda f: f[1]):
    if path.suffix.lower() == ".vti":
        reader = vtk.vtkXMLImageDataReader()
    else:
        reader = vtk.vtkStructuredPointsReader()
        reader.ReadAllScalarsOn()
        reader.ReadAllColorScalarsOn()
        reader.ReadAllVectorsOn()
        reader.ReadAllNormalsOn()
        reader.ReadAllTensorsOn()
        reader.ReadAllTCoordsOn()
        reader.ReadAllFieldsOn()
    reader.SetFileName(str(path))
    reader.Update()
    data = reader.GetOutput()
    if data is None or data.GetNumberOfPoints() == 0:
        continue
    points = data.GetPointData()
    arrays = []
    for i in range(points.GetNumberOfArrays()):
        a = points.GetAbstractArray(i)
        if a.IsA("vtkBitArray"):
            values = numpy.array([a.GetValue(j) for j in range(a.GetNumberOfValues())], numpy.float64)
        else:
            values = numpy_support.vtk_to_numpy(a).astype(numpy.float64)
        arrays.append("%s:%s:%d:%s" % (a.GetName(), a.GetDataTypeAsString(), a.GetNumberOfComponents(),
                                       hashlib.sha256(values.astype("<f8").tobytes()).hexdigest()))
    print(name, " ".join(str(v) for v in data.GetDimensions()), " ".join(repr(float(v)) for v in data.GetSpacing()),
          " ".join(repr(float(v)) for v in data.GetOrigin()), ";".join(sorted(arrays)), sep="\t")
