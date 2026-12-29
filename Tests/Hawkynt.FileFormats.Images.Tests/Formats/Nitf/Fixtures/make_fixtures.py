"""Makes the fixtures called gdal-* and cut-*, which hold what no small file of the test suites does.

usage: make_fixtures.py <directory> <U_0001a.ntf>        (needs numpy, rasterio and the cjpeg of libjpeg-turbo 3)

gdal-*: written by GDAL's NITF driver; for lossless JPEG (C5), which GDAL does not know, cjpeg makes the picture and takes the
place of the one GDAL wrote. cut-*: the ARIDPCM image of a JITC file of 378 KB, https://download.osgeo.org/gdal/data/nitf/nitf1.1.
"""

import pathlib
import subprocess
import sys
import warnings

import numpy
import rasterio
import rasterio.io
import rasterio.shutil

warnings.filterwarnings("ignore")
TARGET = pathlib.Path(sys.argv[1])


def samples(bands, height, width, kind):
    y, x = numpy.mgrid[0:height, 0:width]
    wave = numpy.stack([(numpy.sin(x / 7 + b) * numpy.cos(y / 5) + 1) / 2 for b in range(bands)])
    if numpy.issubdtype(kind, numpy.complexfloating):
        return (wave * 90 - 1j * wave[:, ::-1]).astype(kind)
    if numpy.issubdtype(kind, numpy.floating):
        return (wave * 1500 - 400).astype(kind)
    limits = numpy.iinfo(kind)
    return numpy.floor(limits.min + wave * (float(limits.max) - limits.min) * 0.999).astype(kind)


def make(name, bands=1, height=31, width=45, kind="u1", **options):
    target = TARGET / f"gdal-{name}.ntf"
    with rasterio.open(target, "w", driver="NITF", count=bands, height=height, width=width, dtype=numpy.dtype(kind).name, FDT="20260301000000", IDATIM="20260301000000", **options) as file:
        file.write(samples(bands, height, width, numpy.dtype(kind)))
    pathlib.Path(f"{target}.aux.xml").unlink(missing_ok=True)
    return target


for kind in ("u1", "u2", "i2", "u4", "i4", "f4", "f8", "c8"):
    make(f"sample-{kind}", kind=kind)
make("blocks", bands=2, kind="u2", BLOCKXSIZE=16, BLOCKYSIZE=16)
make("nsif", bands=3, FHDR="NSIF01.00", IREP="RGB")
for name, bands, options in (("jpeg", 1, {"BLOCKXSIZE": 32, "BLOCKYSIZE": 32}), ("jpeg-colors", 3, {})):
    # GDAL writes JPEG only of what is there already.
    with rasterio.io.MemoryFile() as memory:
        with memory.open(driver="GTiff", count=bands, height=40, width=70, dtype="uint8", **({"photometric": "RGB"} if bands == 3 else {})) as file:
            file.write(samples(bands, 40, 70, numpy.dtype("u1")))
        rasterio.shutil.copy(memory.name, TARGET / f"gdal-{name}.ntf", driver="NITF", IC="C3", FDT="20260301000000", IDATIM="20260301000000", **options)
make("utm-north", ICORDS="N", crs="EPSG:32615", transform=rasterio.Affine(10, 0, 500000, 0, -10, 3600000))
make("utm-south", ICORDS="S", crs="EPSG:32733", transform=rasterio.Affine(10, 0, 500000, 0, -10, 6600000))
make("degrees", ICORDS="D", crs="EPSG:4326", transform=rasterio.Affine(0.25, 0, 5, 0, -0.25, 50))
make("seconds", ICORDS="G", crs="EPSG:4326", transform=rasterio.Affine(1 / 60, 0, -5, 0, -1 / 60, -40))
corners = "+33.000000-117.000000", "+33.000000-116.956000", "+32.970000-116.956000", "+32.970000-117.000000"
make("blocka", ICORDS="G", crs="EPSG:4326", transform=rasterio.Affine(0.001, 0, -117.0005, 0, -0.001, 33.0005),
     TRE="BLOCKA=01" + "00000" + "00031" + "000" + "000" + " " * 16 + corners[1] + corners[2] + corners[3] + corners[0] + "010.0")
make("geolob", ICORDS="G", crs="EPSG:4326", transform=rasterio.Affine(0.01, 0, 20, 0, -0.01, 10), TRE="GEOLOB=" + "000036000" + "000036000" + "+0020.000000000" + "+0010.000000000")

(TARGET / "gdal-jpeg-colors.ntf.aux.xml").unlink(missing_ok=True)

for bits, predictor in ((8, 7), (12, 4), (16, 1)):
    height, width = 23, 37
    picture = samples(1, height, width, numpy.dtype("u2"))[0] >> 16 - bits
    header = f"P5\n{width} {height}\n{(1 << bits) - 1}\n".encode()
    stream = subprocess.run(["cjpeg", "-precision", str(bits), "-lossless", str(predictor)], input=header + picture.astype("u1" if bits == 8 else ">u2").tobytes(), stdout=subprocess.PIPE, check=True).stdout
    path = make("scratch", height=height, width=width, kind="u1" if bits == 8 else "u2")
    data = path.read_bytes()
    path.unlink()
    length, subheader, size = int(data[354:360]), int(data[363:369]), int(data[369:379])
    image = bytearray(data[length:length + subheader])

    # IC is followed by COMRAT once there is a compression; ABPP is 17 bytes behind the width.
    place = image.index(b"NC", 373 - 2)
    image[place:place + 2] = b"C500.0"
    start = image.index(b"INT" if bits != 1 else b"B  ", 333)
    image[start + 19:start + 21] = b"%02d" % bits
    head = bytearray(data[:length])
    head[363:379] = b"%06d%010d" % (len(image), len(stream))
    head[342:354] = b"%012d" % (length + len(image) + len(stream))
    (TARGET / f"cjpeg-lossless-{bits}.ntf").write_bytes(bytes(head + image) + stream)

# The counts and lengths of the segments begin after the length of the header, at 394 in NITF 1.1.
data = pathlib.Path(sys.argv[2]).read_bytes()
length, count = int(data[394:400]), int(data[400:403])
sizes = [(int(data[403 + i * 16:409 + i * 16]), int(data[409 + i * 16:419 + i * 16])) for i in range(count)]
start = length + sum(a + b for a, b in sizes[:3])
subheader, size = sizes[3]
head = data[:400] + b"001" + b"%06d%010d" % (subheader, size) + b"000" * 5 + b"00000" * 2
head = head[:382] + b"%012d%06d" % (len(head) + subheader + size, len(head)) + head[400:]
(TARGET / "cut-U_0001a.ntf").write_bytes(head + data[start:start + subheader + size])
