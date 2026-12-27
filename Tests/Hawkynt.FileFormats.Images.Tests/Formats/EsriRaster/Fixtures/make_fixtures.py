"""Writes the spec-* rasters and spec-expected.tsv: layouts Esri's paper describes, laid out here with numpy alone.

usage: make_fixtures.py <directory>        (needs numpy)

GDAL reads neither samples of fewer than eight bits as Esri packs them nor rows with bytes to spare, so what is
expected of these files is what went into them. Columns: file, columns, rows, bands, SHA-256 of the values as
little-endian doubles, band after band, top row first.
"""
import hashlib
import pathlib
import sys

import numpy

folder = pathlib.Path(sys.argv[1])
random = numpy.random.RandomState(623)
lines = []


def bits_of(values, bits):
    """The bits of each value, high bit first, as one more axis."""
    return (values[..., None].astype(numpy.int64) >> numpy.arange(bits - 1, -1, -1) & 1).astype(numpy.uint8)


def packed(rows, bits, size):
    """Rows of values packed into rows of `size` bytes."""
    data = numpy.packbits(bits_of(rows, bits).reshape(len(rows), -1), axis=1)
    return numpy.pad(data, ((0, 0), (0, size - data.shape[1])), constant_values=0xA5)


def write(name, values, header, data):
    bands, height, width = values.shape
    folder.joinpath(name).write_bytes(data)
    folder.joinpath(name).with_suffix(".hdr").write_text(f"nrows {height}\nncols {width}\nnbands {bands}\n{header}", newline="\n")
    lines.append(f"{name}\t{width}\t{height}\t{bands}\t{hashlib.sha256(values.astype('<f8').tobytes()).hexdigest()}\n")


# One bit, as Esri packs it, and a comment behind a value.
a = random.randint(0, 2, (1, 7, 13))
write("spec-1bit.bil", a, "nbits 1 a comment\n", packed(a[0], 1, 2).tobytes())

# Four bits in three bands: the paper's own example of a row of two and a half bytes, with one byte more at its end.
a = random.randint(0, 16, (3, 5, 5))
rows = numpy.concatenate([packed(band, 4, 3) for band in a], axis=1)
write("spec-4bit-padded.bil", a, "nbits 4\nbandrowbytes 3\ntotalrowbytes 10\nlayout bil\n", numpy.pad(rows, ((0, 0), (0, 1))).tobytes())

# The same as BIP: the bands of a pixel follow each other without a gap, and only rows are whole bytes.
write("spec-4bit.bip", a, "nbits 4\nlayout bip\n", packed(a.transpose(1, 2, 0).reshape(5, 15), 4, 8).tobytes())

# Three bits, so that samples cross bytes, with a sign.
a = random.randint(-4, 4, (2, 4, 11))
write("spec-3bit-signed.bsq", a, "nbits 3\nlayout bsq\npixeltype signedint\n", b"".join(packed(band, 3, 5).tobytes() for band in a))

# Bytes in rows with some to spare, behind another header.
a = random.randint(0, 256, (3, 4, 9))
rows = numpy.concatenate([packed(band, 8, 12) for band in a], axis=1)
write("spec-skip-padded.bil", a, "nbits 8\nskipbytes 128\nbandrowbytes 12\ntotalrowbytes 36\n", bytes(range(128)) + rows.tobytes())

# Words with the high byte first and a gap between the bands.
a = random.randint(0, 65536, (2, 6, 5))
write("spec-gap.bsq", a, "nbits 16\nbyteorder M\nlayout bsq\nbandgapbytes 7\n", (b"\xee" * 7).join(band.astype(">u2").tobytes() for band in a))

folder.joinpath("spec-expected.tsv").write_text("".join(lines), newline="\n")
