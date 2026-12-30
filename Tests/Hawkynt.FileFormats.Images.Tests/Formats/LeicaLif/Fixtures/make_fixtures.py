"""Writes the made-up Leica files of this folder, without any code of this package.

usage: python make_fixtures.py  (with numpy and tifffile; ImageMagick's magick for the JPEG)
They hold what no real file at hand has: version 1, 12 bits, floats, tiles, colour in two channels, and projects.
"""
import struct
import subprocess
import tempfile
import zlib
from pathlib import Path
from urllib.parse import quote

import numpy
import tifffile

HERE = Path(__file__).parent
UNITS = {1: "m", 2: "m", 3: "m", 4: "s", 10: ""}


def text(value):
    data = value.encode("utf-16-le")
    return struct.pack("<IIBI", 0x70, len(data) + 5, 0x2A, len(data) // 2) + data


def block(name, data, version=2):
    name = name.encode("utf-16-le")
    size = struct.pack("<I" if version == 1 else "<Q", len(data))
    return struct.pack("<IIB", 0x70, 6 + len(size) + len(name), 0x2A) + size + struct.pack("<BI", 0x2A, len(name) // 2) + name + data


def description(channels, dimensions):
    """channels: (data type, bits, tag, table, bytes from the start); dimensions: (number, count, bytes to the next)."""
    return ("<ImageDescription><Channels>" + "".join(
        f'<ChannelDescription DataType="{t}" ChannelTag="{g}" Resolution="{r}" NameOfMeasuredQuantity="" Min="0" Max="{2 ** r - 1}" Unit="" '
        f'LUTName="{l}" IsLUTInverted="0" BytesInc="{b}" BitInc="0"><ChannelProperty><Key>DyeName</Key><Value>Leica/{l}</Value></ChannelProperty></ChannelDescription>'
        for t, r, g, l, b in channels) + "</Channels><Dimensions>" + "".join(
        f'<DimensionDescription DimID="{d}" NumberOfElements="{n}" Origin="1.0e-06" Length="{(n - 1) * 2e-6:.6e}" Unit="{UNITS[d]}" BitInc="0" BytesInc="{b}"/>'
        for d, n, b in dimensions) + "</Dimensions></ImageDescription>")


def element(name, image, size, memory="MemBlock_1", files="", extra=""):
    return (f'<Element Name="{name}" Visibility="1" CopyOption="1" UniqueID="id-{name}"><Data><Image TextDescription="">{image}{extra}</Image></Data>'
            f'<Memory Size="{size}" MemoryBlockID="{memory}">{files}</Memory><Children/></Element>')


def folder(name, children):
    return (f'<Element Name="{name}" Visibility="1" CopyOption="1" UniqueID="id-{name}"><Data><Experiment IsSavedFlag="1"/></Data>'
            f'<Memory Size="0" MemoryBlockID="MemBlock_0"/><Children>{children}</Children></Element>')


def root(content, version=2):
    return f'<LMSDataContainerHeader Version="{version}">{content}</LMSDataContainerHeader>'


def lif(name, elements, blocks, version=2):
    (HERE / name).write_bytes(
        text(root(folder(name, "".join(elements)), version)) + block("MemBlock_0", b"", version)
        + b"".join(block(f"MemBlock_{i + 1}", b, version) for i, b in enumerate(blocks)))


def lof(xml, data):
    return text("LMS_Object_File") + struct.pack("<BIBIBQ", 0x2A, 2, 0x2A, 2, 0x2A, len(data)) + data + text(xml)


def ramp(shape, kind, top):
    """Numbers without a pattern a shifted reader would also show."""
    count = int(numpy.prod(shape))
    return ((numpy.arange(count, dtype=numpy.uint64) * 2654435761 >> 7) % (top + 1)).astype(kind).reshape(shape)


def png(path, plane):
    height, width = plane.shape[:2]
    colour = 2 if plane.ndim == 3 else 0
    rows = b"".join(b"\0" + r.astype(r.dtype.newbyteorder(">")).tobytes() for r in plane)
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, plane.itemsize * 8, colour, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def bmp(path, plane):
    """Eight bits with a grey palette, or 24 bits, the last row first."""
    height, width = plane.shape[:2]
    colour = plane.ndim == 3
    palette = b"" if colour else b"".join(bytes((i, i, i, 0)) for i in range(256))
    rows = b"".join((r[:, ::-1] if colour else r).tobytes().ljust((width * (3 if colour else 1) + 3) // 4 * 4, b"\0") for r in plane[::-1])
    path.write_bytes(b"BM" + struct.pack("<IIIIiiHHIIiiII", 54 + len(palette) + len(rows), 0, 54 + len(palette), 40, width, height, 1, 24 if colour else 8,
                                         0, len(rows), 0, 0, 0 if colour else 256, 0) + palette + rows)


# Bio-Formats guesses the padding of rows from the space between blocks unless the width divides by four.
W, H = 16, 9
GREY = (0, 8, 0, "Gray", 0)

# Version 1: two channels of 12 bits in three planes, and a recording that was stopped before its first sample.
stack = ramp((3, 2, H, W), "<u2", 4095)
plane = W * H * 2
lif("version1.lif", [
    element("stack", description([(0, 12, 0, "Green", 0), (0, 12, 0, "Red", plane)], [(1, W, 2), (2, H, W * 2), (3, 3, plane * 2)]), stack.nbytes),
    element("stopped", description([GREY], [(1, W, 1), (2, H, W)]), 0, "MemBlock_2")], [stack.tobytes(), b""], 1)

# A mosaic of 2x2 tiles at two times in three channels, with a time for each picture.
mosaic = ramp((2, 4, 3, H, W), "u1", 255)
plane = W * H
tiles = "".join(f'<Tile FieldX="{i % 2}" FieldY="{i // 2}" PosX="{i % 2 * 0.001:.6f}" PosY="{i // 2 * 0.002:.6f}" PosZ="0.5"/>' for i in range(4))
times = " ".join(f"{0x1D7EDBC12345678 + i * 10000000:x}" for i in range(24))
lif("mosaic.lif", [element(
    "TileScan", description([(0, 8, 0, c, i * plane) for i, c in enumerate(("Blue", "Green", "Red"))], [(1, W, 1), (2, H, W), (10, 4, plane * 3), (4, 2, plane * 12)]),
    mosaic.nbytes, extra=f'<TimeStampList NumberOfTimeStamps="24">{times}</TimeStampList><Attachment Name="TileScanInfo" FlipX="0" FlipY="0" SwapXY="0">{tiles}</Attachment>')],
    [mosaic.tobytes()])

# Colour in rows padded to four bytes; two channels of colour each; floats of 16 and 32 bits; 32-bit whole numbers.
padded = numpy.zeros((H, 40), "u1")
padded[:, :39] = ramp((H, 39), "u1", 255)
pair = ramp((2, 2, H, W, 3), "u1", 255)
half = (ramp((H, W), "<u2", 4000).astype("<f4") / 16 - 100).astype("<f2")
single = ramp((H, W), "<u4", 100000).astype("<f4") / 7 - 1000
wide = ramp((H, W), "<u4", 1 << 23)
bgr = [(0, 8, 3, "Blue", 0), (0, 8, 2, "Green", 1), (0, 8, 1, "Red", 2)]
plane = W * H * 3
lif("kinds.lif", [
    element("padded colour", description(bgr, [(1, 13, 3), (2, H, 40)]), padded.nbytes, "MemBlock_1"),
    element("two colours", description(bgr + [(t, r, g, l, b + plane) for t, r, g, l, b in bgr], [(1, W, 3), (2, H, W * 3), (3, 2, plane * 2)]), pair.nbytes, "MemBlock_2"),
    element("half", description([(1, 16, 0, "Gray", 0)], [(1, W, 2), (2, H, W * 2)]), half.nbytes, "MemBlock_3"),
    element("single", description([(1, 32, 0, "Gray", 0)], [(1, W, 4), (2, H, W * 4)]), single.nbytes, "MemBlock_4"),
    element("wide", description([(0, 32, 0, "Gray", 0)], [(1, W, 4), (2, H, W * 4)]), wide.nbytes, "MemBlock_5"),
], [a.tobytes() for a in (padded, pair, half, single, wide)])

# An old LOF has no header around its data.
old = ramp((H, W), "u1", 255)
(HERE / "old.lof").write_bytes(lof(f"<Data><Image TextDescription=\"\">{description([GREY], [(1, W, 1), (2, H, W)])}</Image></Data><Memory Size=\"{old.nbytes}\" MemoryBlockID=\"MemBlock_7\"/>".partition("<Memory")[0], old.tobytes()))

# Projects: a folder names descriptions and another folder, these name the files with the samples.
project = HERE / "project"
for name in ("Metadata", "Images"):
    (project / name).mkdir(parents=True, exist_ok=True)
DECLARATION = '<?xml version="1.0"?>'


def xlif(name, image, size, files):
    frames = "".join(f'<Frame File="..\\Images\\{quote(f)}" Offset="{o}" Size="{s}" UUID=""/>' for f, o, s in files)
    (project / "Metadata" / f"{name}.xlif").write_text(DECLARATION + root(element(name, image, size, "", frames)), "utf-8")
    return f'<Reference File="Metadata\\{quote(name)}.xlif" UUID="id-{name}"/>'


def frames(name, data, write, suffix):
    """A file for each plane of each channel, planes of a channel after each other, as LAS X lists them."""
    result = []
    for c in range(data.shape[1]):
        for z in range(data.shape[0]):
            file = f"{name} z{z} c{c}{suffix}"
            write(project / "Images" / file, data[z, c])
            result.append((file, (z * data.shape[1] + c) * data[0, 0].nbytes, data[0, 0].nbytes))
    return result


def stacked(bits, data):
    size, plane = data.itemsize, data[0, 0].nbytes
    return description([(0, bits, 0, l, i * plane) for i, l in enumerate(("Green", "Red")[:data.shape[1]])],
                       [(1, W, size), (2, H, W * size)] + ([(3, data.shape[0], plane * data.shape[1])] if data.shape[0] > 1 else []))


eight, twelve = ramp((3, 2, H, W), "u1", 255), ramp((2, 2, H, W), "<u2", 4095)
colour = ramp((1, 1, H, W, 3), "u1", 255)
in_colour = description(bgr, [(1, W, 3), (2, H, W * 3)])
save = lambda path, plane: tifffile.imwrite(path, plane, metadata=None, compression="zlib" if plane.itemsize == 2 else None)
references = [
    xlif("tif", stacked(12, twelve), twelve.nbytes, frames("tif", twelve, save, ".tif")),
    xlif("png", stacked(8, eight), eight.nbytes, frames("png", eight, png, ".png")),
    xlif("bmp", stacked(8, eight), eight.nbytes, frames("bmp", eight, bmp, ".bmp")),
    xlif("colour tif", in_colour, colour.nbytes, frames("colour", colour, save, ".tif")),
    xlif("colour png", in_colour, colour.nbytes, frames("colour", colour, png, ".png")),
    xlif("colour bmp", in_colour, colour.nbytes, frames("colour", colour, bmp, ".bmp")),
]

(project / "Images" / "samples.lof").write_bytes(lof(root(element("lof", stacked(12, twelve), twelve.nbytes)), twelve.tobytes()))
references.append(xlif("lof", stacked(12, twelve), twelve.nbytes, [("samples.lof", 0, twelve.nbytes)]))

tifffile.imwrite(project / "Images" / "pages.ome.tif", twelve.reshape((-1, H, W)), metadata=None, photometric="minisblack")
paged = xlif("pages", stacked(12, twelve), twelve.nbytes, [("pages.ome.tif", 0, twelve.nbytes)])

with tempfile.TemporaryDirectory() as folder_:
    png(Path(folder_) / "grey.png", numpy.add.outer(numpy.arange(H), numpy.arange(W)).astype("u1") * 9)
    subprocess.run(["magick", f"{folder_}/grey.png", "-type", "TrueColor", "-sampling-factor", "4:4:4", "-quality", "95", str(project / "Images" / "grey.jpg")], check=True)
jpeg = xlif("jpeg", description([GREY], [(1, W, 1), (2, H, W)]), W * H, [("grey.jpg", 0, W * H)])
deep = xlif("deep jpeg", description([(0, 12, 0, "Gray", 0)], [(1, W, 2), (2, H, W * 2)]), W * H * 2, [("grey.jpg", 0, W * H * 2)])

def write(name, children, data="Experiment", encoding="utf-8"):
    text_ = DECLARATION + root(folder(name, children)).replace("<Experiment", "<" + data)
    (project / name).write_text(text_, encoding)


write("Whole.xlef", "".join(references))
write("Jpeg.xlef", jpeg)
write("Deep Jpeg.xlef", deep)
write("Inner Folder.xlcf", paged, "Collection", "utf-16")
write("Rest.xlef", '<Reference File="inner%20folder.xlcf" UUID=""/><Reference File="Metadata\\not there.xlif" UUID=""/>')
