"""Writes gdal-* and made-* products, and what GDAL and pds4_tools make of the products in a directory.

usage: capture_oracle.py <directory> [--read]        (needs rasterio, which brings GDAL, and pds4_tools)

The gdal-* products are written by GDAL and the made-* ones by this script, unless --read is given. Then every array of
every label is read. expected.tsv has what GDAL reads; its columns: file, place of the array in the label, columns, rows,
bands, GDAL's type, scaling factor, value offset, the six terms of the geotransform, SHA-256 of the elements with their
low byte first, band after band, top row first, and SHA-256 of the mask, a byte an element, 0 where GDAL sees no
measurement ("-" for complex numbers, of which it makes none). expected-pds4_tools.tsv has what pds4_tools reads: file,
place of the array, and SHA-256 of the elements with their low byte first in the order they are stored.
"""
import hashlib
import os
import pathlib
import re
import sys
import warnings
import xml.etree.ElementTree

import numpy

os.environ["GDAL_PAM_ENABLED"] = "NO"  # no .aux.xml beside the files

import pds4_tools
import rasterio
from rasterio.errors import RasterioIOError
from rasterio.transform import Affine

warnings.filterwarnings("ignore")
folder = pathlib.Path(sys.argv[1])
random = numpy.random.RandomState(2009)


def write(name, shape, dtype, **options):
    kind = numpy.dtype(dtype)
    if kind.kind in "ui":
        limits = numpy.iinfo(kind)
        values = random.randint(max(limits.min, -30000), min(limits.max, 30000), shape).astype(kind)
        values.reshape(-1)[:2] = limits.min, limits.max
    else:
        values = random.uniform(-100, 100, shape).astype(kind)
        if kind.kind == "c":
            values += 1j * random.uniform(-100, 100, shape)

    if options.get("nodata") is not None:
        values.reshape(-1)[3:5] = options["nodata"]

    scale, offset = options.pop("scale", None), options.pop("offset", None)
    bands, height, width = shape
    with rasterio.open(folder / name, "w", driver="PDS4", width=width, height=height, count=bands, dtype=dtype, **options) as product:
        product.write(values)
        if scale is not None:
            product.scales, product.offsets = [scale] * bands, [offset] * bands


def change(source, target, *changes):
    text = (folder / source).read_text()
    for old, new in changes:
        assert old in text, old
        text = text.replace(old, new)

    (folder / target).write_text(text, newline="\n")


def array(kind, offset, element, axes, rest=""):
    return f"""    <{kind}>
      <offset unit="byte">{offset}</offset>
      <axes>{len(axes)}</axes>
      <axis_index_order>Last Index Fastest</axis_index_order>
      <Element_Array><data_type>{element}</data_type></Element_Array>
""" + "".join(f"      <Axis_Array><axis_name>{name}</axis_name><elements>{count}</elements><sequence_number>{i + 1}</sequence_number></Axis_Array>\n" for i, (name, count) in enumerate(axes)) + rest + f"    </{kind}>\n"


if "--read" not in sys.argv:
    write("gdal-byte.xml", (1, 5, 7), "uint8", nodata=77)
    write("gdal-byte-bip.xml", (3, 5, 7), "uint8", INTERLEAVE="BIP")
    write("gdal-signed-byte.xml", (1, 4, 6), "int8")
    write("gdal-word-bil.xml", (2, 5, 7), "uint16", INTERLEAVE="BIL", nodata=65535)
    write("gdal-signed-map.xml", (1, 5, 9), "int16", crs="+proj=sinu +lon_0=10 +R=3396190 +units=m", transform=Affine(50.5, 0, 1000, 0, -50.5, 2000), nodata=-32768, scale=0.25, offset=-5.5)
    write("gdal-long.xml", (1, 3, 5), "uint32")
    write("gdal-signed-long.xml", (4, 3, 5), "int32", nodata=-99999)
    write("gdal-64.xml", (1, 3, 5), "uint64", nodata=2**63)
    write("gdal-signed-64.xml", (1, 3, 5), "int64", nodata=-2**63)
    write("gdal-single.xml", (2, 5, 6), "float32", nodata=-3.4028226550889045e+38)
    write("gdal-double-bip.xml", (3, 5, 6), "float64", nodata=1.79e200, INTERLEAVE="BIP")
    write("gdal-complex.xml", (1, 3, 4), "complex64")
    write("gdal-complex-128.xml", (1, 3, 4), "complex128")
    write("gdal-tiff.xml", (3, 5, 7), "int16", IMAGE_FORMAT="GEOTIFF", IMAGE_EXTENSION="tif")

    # What GDAL reads and never writes: pictures that are stored upside down or mirrored.
    change("gdal-byte-bip.xml", "made-upside-down.xml", ("Top to Bottom", "Bottom to Top"))
    change("gdal-byte-bip.xml", "made-turned.xml", ("Top to Bottom", "Bottom to Top"), ("Left to Right", "Right to Left"))
    change("gdal-word-bil.xml", "made-mirrored-msb.xml", ("Left to Right", "Right to Left"), ("UnsignedLSB2", "UnsignedMSB2"))

    # What only pds4_tools reads: four axes, and a mask that leaves the special constant alone.
    words = random.randint(0, 65536, 2 * 3 * 4 * 5).astype(">u2")
    words[[7, 11]] = 0x8001
    (folder / "made-axes.dat").write_bytes(b"xyz" + words.tobytes())
    (folder / "made-axes.xml").write_text("""<?xml version="1.0" encoding="UTF-8"?>
<Product_Observational xmlns="http://pds.nasa.gov/pds4/pds/v1">
  <Identification_Area><logical_identifier>urn:nasa:pds:made:data:axes</logical_identifier><title>Four axes and a bit mask</title></Identification_Area>
  <File_Area_Observational>
    <File><file_name>made-axes.dat</file_name></File>
""" + array("Array", 3, "UnsignedMSB2", [("Time", 2), ("Band", 3), ("Line", 4), ("Sample", 5)])
        + array("Array_2D", 3, "UnsignedMSB2", [("Line", 12), ("Sample", 10)], "      <Special_Constants><missing_constant>32769</missing_constant></Special_Constants>\n      <Object_Statistics><bit_mask>0000111111111110</bit_mask></Object_Statistics>\n")
        + """  </File_Area_Observational>
</Product_Observational>
""", newline="\n")


def places(path):
    """Every array of a label as GDAL counts them, by file area and by array in it, or None for one with more than three axes, which GDAL passes over."""
    text = re.sub(rb"^\s*<!--.*?-->\s*(?=<\?xml)", b"", path.read_bytes(), flags=re.S)
    names = lambda parent: [(child, child.tag.rpartition("}")[2]) for child in parent if isinstance(child.tag, str)]
    areas = [child for child, name in names(xml.etree.ElementTree.fromstring(text)) if name in ("File_Area_Observational", "File_Area_Ancillary")]
    result = []
    for a, area in enumerate(areas):
        counted = 0
        for array, name in names(area):
            if name == "Array" or name.startswith("Array_"):
                known = sum(name == "Axis_Array" for _, name in names(array)) <= 3
                counted += known
                result.append((a + 1, counted) if known else None)

    return result


def digest(data):
    return hashlib.sha256(data).hexdigest()


def low_first(values):
    return values.astype(values.dtype.newbyteorder("<")).tobytes()


lines, others = [], []
for path in sorted(folder.rglob("*.xml")):
    name = path.relative_to(folder)
    if path.name.startswith("missing_constant_"):
        continue  # GDAL's tests of the label alone: the data is cut off, which GDAL fills with zeros
    arrays = places(path)
    for i, counted in enumerate(arrays):
        if counted is None:
            continue

        try:
            with rasterio.open("PDS4:{}:{}:{}".format(path, *counted)) as product:
                values = product.read()
                mask = "-" if product.dtypes[0].startswith("complex") else digest((numpy.stack([product.read_masks(b + 1) for b in range(product.count)]) > 0).astype("u1").tobytes())
                lines.append("\t".join(map(str, [name, i, product.width, product.height, product.count, product.dtypes[0], repr(float(product.scales[0])), repr(float(product.offsets[0])),
                                                 *(repr(float(v)) for v in product.transform.to_gdal()), digest(low_first(values)), mask])))
        except (RasterioIOError, UnicodeDecodeError) as error:
            print(name, i, "not read by GDAL:", error.__cause__ or error, file=sys.stderr)

    if arrays:
        try:
            structures = [s for s in pds4_tools.read(str(path), quiet=True, lazy_load=True, no_scale=True) if s.is_array()]
            others += ["\t".join(map(str, [name, i, digest(low_first(numpy.ma.getdata(s.data)))])) for i, s in enumerate(structures)]
        except Exception as error:
            print(name, "not read by pds4_tools:", error, file=sys.stderr)

for name, content in ("expected.tsv", lines), ("expected-pds4_tools.tsv", others):
    folder.joinpath(name).write_text("\n".join(content) + "\n", newline="\n")
