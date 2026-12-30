"""Writes expected.tsv: what GDAL and djpeg read of the images of every NITF file of a directory.

usage: capture_oracle.py <directory>        (needs numpy, rasterio and the djpeg of libjpeg-turbo 3)

Columns: name, image, width, height, bands, IC, SHA-256 of all samples band by band as little-endian doubles (0 where there
is no pixel, and for complex numbers all imaginary parts behind the real ones), geotransform, EPSG code, SHA-256 of the
colours of the palette, and who read it. "-" stands for nothing. GDAL
adds a transparent colour to palettes, which is left out.

djpeg reads what GDAL cannot or gets wrong: lossless JPEG (C5), pictures that leave out their quantization table, for which
GDAL takes the order of the table to be another than it is, and red, green and blue that no marker names, which GDAL takes
for luminance and colour differences. No program at hand reads the ARIDPCM image right: GDAL's table lacks an entry. It is
left out here, and so is everything without an image.
"""

import hashlib
import os
import pathlib
import subprocess
import sys
import warnings

import numpy
import rasterio

warnings.filterwarnings("ignore")
os.environ["GDAL_PAM_ENABLED"] = "NO"
FOLDER = pathlib.Path(sys.argv[1])

# MIL-STD-188-198A, the first two of the five default tables, in zigzag order, from GDAL's jpgdataset.cpp.
QUANTIZATION = {
    b"00.1": [8, 72, 72, 72, 72, 72, 72, 72, 72, 72, 78, 74, 76, 74, 78, 89, 81, 84, 84, 81, 89, 106, 93, 94, 99, 94, 93, 106, 129, 111, 108, 116,
              116, 108, 111, 129, 135, 128, 136, 145, 136, 128, 135, 155, 160, 177, 177, 160, 155, 193, 213, 228, 213, 193, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255],
    b"00.2": [8, 36, 36, 36, 36, 36, 36, 36, 36, 36, 39, 37, 38, 37, 39, 45, 41, 42, 42, 41, 45, 53, 47, 47, 50, 47, 47, 53, 65, 56, 54, 59,
              59, 54, 56, 65, 68, 64, 69, 73, 69, 64, 68, 78, 81, 89, 89, 81, 78, 98, 108, 115, 108, 98, 130, 144, 144, 130, 178, 190, 178, 243, 243, 255],
}


def from_jpeg(path, code):
    data = path.read_bytes()
    start = data.index(b"\xff\xd8\xff")
    stream = data[start:]
    extra = b""
    if code == "C3" and b"\xff\xdb\x00" not in stream:
        rate = data[:start][data.index(b"C300.") + 2:][:4]
        extra += b"\xff\xdb\x00\x43\x00" + bytes(QUANTIZATION[rate])
    if b"YCbCr601" not in data[:start] and b"RGB     " in data[:start]:
        # Adobe's marker with a transform of 0: the components are colours.
        extra += b"\xff\xee\x00\x0eAdobe\x00\x64\x00\x00\x00\x00\x00"
    picture = subprocess.run(["djpeg", "-pnm"], input=stream[:2] + extra + stream[2:], stdout=subprocess.PIPE, check=True).stdout
    kind, size, limit, pixels = picture.split(b"\n", 3)
    width, height = map(int, size.split())
    bands = 3 if kind == b"P6" else 1
    return numpy.frombuffer(pixels, "u1" if int(limit) < 256 else ">u2").reshape(height, width, bands).transpose(2, 0, 1).astype("f8")


def digest(values):
    return hashlib.sha256((values.astype("<f8") + 0.0).tobytes()).hexdigest()


rows = []
for path in sorted(p for p in FOLDER.iterdir() if p.suffix in (".ntf", ".nsf")):
    index = 0
    while not path.name.startswith("cut-"):
        try:
            source = rasterio.open(f"NITF_IM:{index}:{path}")
        except rasterio.errors.RasterioError:
            break
        with source:
            code = source.tags().get("NITF_IC")
            if code is None:
                break
            who = "djpeg" if code == "C5" or path.name.startswith(("U_1005", "U_1033", "U_2001d")) else "gdal"
            values = from_jpeg(path, code) if who == "djpeg" else source.read()
            if source.nodata is not None:
                values = numpy.where((values == source.nodata).all(axis=0), 0, values)
            values = numpy.nan_to_num(values, nan=0)
            if numpy.iscomplexobj(values):
                values = numpy.concatenate([part for band in values for part in (band.real[None], band.imag[None])])
            place = "-" if source.transform.is_identity else " ".join(repr(t) for t in source.transform.to_gdal())
            code_of_system = source.crs.to_epsg() if source.crs else None
            colors = "-"
            if source.tags().get("NITF_IREP") == "RGB/LUT":
                table = source.colormap(1)
                colors = hashlib.sha256(bytes(c for i in sorted(table) if table[i][3] for c in table[i][:3])).hexdigest()
            rows.append([path.name, index, source.width, source.height, len(values) // (2 if source.dtypes[0].startswith("complex") else 1), code, digest(values), place, code_of_system or "-", colors, who])
        index += 1

(FOLDER / "expected.tsv").write_text("".join("\t".join(map(str, row)) + "\n" for row in rows), encoding="ascii", newline="\n")
