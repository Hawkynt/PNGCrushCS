"""Makes the SPIDER fixtures: one with Pillow's writer, the others laid out by hand after
https://spider-em.github.io/SPIDER/docs/image_doc.html and fourier.html with numpy.

Run with a Python that has numpy and Pillow: python make_fixtures.py <folder> > truth.tsv
Prints, for each file it lays out, the numbers it put in: file, columns, rows, slices, images,
IFORM, byte order and the sha-256 of every number as little-endian float32, image after image.
"""
import hashlib, math, struct, sys
import numpy
from PIL import Image

folder = sys.argv[1] if len(sys.argv) > 1 else "."


def header(nx, ny, nz, iform, istack=0, maxim=0, imgnum=0, irec=None, title=b"", extra=None, order="<"):
    lenbyt = nx * 4
    labrec = 1024 // lenbyt + (1 if 1024 % lenbyt else 0)
    labbyt = labrec * lenbyt
    words = [0.0] * (labbyt // 4)
    words[0], words[1], words[4] = nz, ny, iform
    words[2] = irec if irec is not None else ny * nz + labrec
    words[11], words[12], words[21], words[22] = nx, labrec, labbyt, lenbyt
    words[23], words[25], words[26] = istack, maxim, imgnum
    for k, v in (extra or {}).items():
        words[k - 1] = v
    data = bytearray(struct.pack(order + "%df" % len(words), *words))
    # Date (11 characters in words 212-214), time (215-216) and title (217-256).
    text = b"27-DEC-2026".ljust(12) + b"12:34:56" + title.ljust(160)
    data[211 * 4:211 * 4 + len(text)] = text
    return bytes(data)


def values(shape, seed, scale=1.0):
    rng = numpy.random.default_rng(seed)
    return (rng.standard_normal(shape) * scale).astype(numpy.float32)


def write(name, chunks):
    with open(f"{folder}/{name}", "wb") as out:
        for chunk in chunks:
            out.write(chunk)


def truth(name, nx, ny, nz, images, iform, order, numbers):
    digest = hashlib.sha256(numpy.asarray(numbers, "<f4").tobytes()).hexdigest()
    print("\t".join(map(str, [name, nx, ny, nz, images, iform, "big" if order == ">" else "little", digest])))


# Pillow's own writer: a 2-D image of fractions, little-endian.
pillow = numpy.linspace(-3.5, 9.25, 13 * 7, dtype=numpy.float32).reshape(7, 13)
Image.fromarray(pillow, mode="F").save(f"{folder}/pillow-written.spi", format="SPIDER")
truth("pillow-written.spi", 13, 7, 1, 1, 1, "<", pillow)

# A big-endian 3-D volume of 9 x 5 x 3 with angles, a pixel size and a title.
volume = values((3, 5, 9), 1, 100)
write("volume-be.spi", [header(9, 5, 3, 3, title=b"made-up volume", order=">",
                               extra={14: 1, 15: 10.5, 16: -20.25, 17: 30, 38: 1.5, 39: 300}),
                        volume.astype(">f4").tobytes()])
truth("volume-be.spi", 9, 5, 3, 1, 3, ">", volume)

# A stack of 5 images of 6 x 4, little-endian: an overall header, then a header before each image.
stack = values((5, 4, 6), 2, 1000)
chunks = [header(6, 4, 1, 1, istack=2, maxim=5, irec=None)]
for k in range(5):
    chunks += [header(6, 4, 1, 1, imgnum=k + 1, extra={15: 5.0 * k}), stack[k].astype("<f4").tobytes()]
write("stack-of-5.spi", chunks)
truth("stack-of-5.spi", 6, 4, 1, 5, 1, "<", stack)

# A stack of 2 volumes of 4 x 3 x 2, big-endian.
volumes = values((2, 2, 3, 4), 3, 10)
chunks = [header(4, 3, 2, 3, istack=2, maxim=2, order=">")]
for k in range(2):
    chunks += [header(4, 3, 2, 3, imgnum=k + 1, order=">"), volumes[k].astype(">f4").tobytes()]
write("stack-of-volumes-be.spi", chunks)
truth("stack-of-volumes-be.spi", 4, 3, 2, 2, 3, ">", volumes)

# 2-D Fourier of an odd 7 x 5 image: rows of NX + 1 = 8 numbers, real and imaginary in turn.
odd = numpy.fft.rfft2(values((5, 7), 4)).astype(numpy.complex64)
write("fourier-2d-odd.spi", [header(8, 5, 1, -11), odd.view(numpy.float32).astype("<f4").tobytes()])
truth("fourier-2d-odd.spi", 8, 5, 1, 1, -11, "<", odd.view(numpy.float32))

# 3-D Fourier of an even 6 x 4 x 2 volume: rows of NX + 2 = 8 numbers.
even = numpy.fft.rfftn(values((2, 4, 6), 5)).astype(numpy.complex64)
write("fourier-3d-even.spi", [header(8, 4, 2, -22), even.view(numpy.float32).astype("<f4").tobytes()])
truth("fourier-3d-even.spi", 8, 4, 2, 1, -22, "<", even.view(numpy.float32))

# A single pixel; LENBYT 4 makes a header of 256 records.
write("one-pixel.spi", [header(1, 1, 1, 1), numpy.array([42.0], "<f4").tobytes()])
truth("one-pixel.spi", 1, 1, 1, 1, 1, "<", [42.0])

# 300 wide: the header is one record of 1200 bytes, more than 1024.
wide = numpy.arange(300 * 2, dtype=numpy.float32).reshape(2, 300) % 251
write("wide.spi", [header(300, 2, 1, 1), wide.astype("<f4").tobytes()])
truth("wide.spi", 300, 2, 1, 1, 1, "<", wide)
