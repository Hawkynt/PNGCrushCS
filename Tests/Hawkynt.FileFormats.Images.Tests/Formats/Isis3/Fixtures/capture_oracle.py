"""Writes gdal-* cubes and expected.tsv: what GDAL's ISIS3 driver makes of the cubes in a directory.

usage: capture_oracle.py <directory> [--read]        (needs rasterio, which brings GDAL)

The gdal-* cubes are written by GDAL first, unless --read is given; then every cube is read by it. Columns: file,
columns, rows, bands, GDAL's type, base, multiplier, the six terms of the geotransform, SHA-256 of the samples as
little-endian doubles, band after band, top row first, and SHA-256 of the mask, a byte a sample, 0 where GDAL sees no
measurement ("-" where it cannot make one, as for samples in a GeoTIFF).
"""
import hashlib
import os
import pathlib
import sys
import warnings

import numpy
os.environ["GDAL_PAM_ENABLED"] = "NO"  # no .aux.xml beside the files

import rasterio
from rasterio.errors import RasterioIOError
from rasterio.transform import Affine

warnings.filterwarnings("ignore")
folder = pathlib.Path(sys.argv[1])
random = numpy.random.RandomState(1998)
SPECIAL = {
    "uint8": [0, 255],
    "uint16": [0, 1, 2, 65534, 65535],
    "int16": [-32768, -32767, -32766, -32765, -32764],
    "float32": numpy.array([0xFF7FFFFB, 0xFF7FFFFC, 0xFF7FFFFD, 0xFF7FFFFE, 0xFF7FFFFF], "<u4").view("<f4"),
}


def write(name, shape, dtype, **options):
    values = random.uniform(-100, 100, shape) if dtype == "float32" else random.randint(1 if dtype != "int16" else -3000, 255 if dtype == "uint8" else 3000, shape)
    values = values.astype(dtype)
    values.reshape(-1)[:len(SPECIAL[dtype])] = SPECIAL[dtype]
    bands, height, width = shape
    with rasterio.open(folder / name, "w", driver="ISIS3", width=width, height=height, count=bands, dtype=dtype, ADD_GDAL_HISTORY="NO", **options) as cube:
        cube.write(values)


if "--read" not in sys.argv:
    write("gdal-byte-rows.cub", (3, 6, 7), "uint8")
    write("gdal-word-tiles.cub", (2, 10, 13), "uint16", TILED="YES", BLOCKXSIZE=4, BLOCKYSIZE=8)
    write("gdal-signed-map.cub", (1, 5, 9), "int16", crs="+proj=sinu +lon_0=10 +R=3396190 +units=m", transform=Affine(50.5, 0, 1000, 0, -50.5, 2000))
    write("gdal-real-detached.lbl", (4, 5, 6), "float32", DATA_LOCATION="EXTERNAL", TILED="YES", BLOCKXSIZE=4, BLOCKYSIZE=4)
    write("gdal-signed-tiff.lbl", (2, 5, 6), "int16", DATA_LOCATION="GEOTIFF", GEOTIFF_AS_REGULAR_EXTERNAL="NO")
    write("gdal-real-tiff.lbl", (1, 5, 6), "float32", DATA_LOCATION="GEOTIFF", GEOTIFF_OPTIONS="COMPRESS=LZW")

    # High byte first, which GDAL reads and never writes.
    values = random.randint(-3000, 3000, (1, 3, 4))
    # GDAL takes no comment on the very first line.
    label = b"""
# A comment first.
OBJECT = IsisCube /* and one more */
  Object = Core
    StartByte = 401  Format = BandSequential
    Group = Dimensions Samples = 4 Lines = 3 Bands = 1 End_Group
    Group = Pixels Type = SignedWord ByteOrder = Msb Base = -5.5 Multiplier = 2.5e-1 END_GROUP = Pixels
  End_Object
End_Object
End
"""
    (folder / "gdal-reads-msb.cub").write_bytes(label.ljust(400, b"\0") + values.astype(">i2").tobytes())

lines = []
for path in sorted(folder.rglob("*")):
    if path.suffix not in (".cub", ".lbl"):
        continue
    try:
        with rasterio.open(path, driver="ISIS3") as cube:
            values = cube.read()
            try:
                mask = hashlib.sha256((numpy.stack([cube.read_masks(i + 1) for i in range(cube.count)]) > 0).astype("u1").tobytes()).hexdigest()
            except RasterioIOError:
                mask = "-"
            lines.append("\t".join(map(str, [path.relative_to(folder), cube.width, cube.height, cube.count, cube.dtypes[0], cube.offsets[0], cube.scales[0], *(repr(float(v)) for v in cube.transform.to_gdal()),
                                             hashlib.sha256(values.astype("<f8").tobytes()).hexdigest(), mask])))
    except RasterioIOError as error:
        print(path.name, "not read:", error.__cause__ or error, file=sys.stderr)

folder.joinpath("expected.tsv").write_text("\n".join(lines) + "\n", newline="\n")
