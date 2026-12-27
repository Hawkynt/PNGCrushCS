"""Lays out IMAGIC .hed/.img pairs with numpy after Image Science's "IMAGIC Formats and Conventions"
(IMAGIC-4D header) and its old IMAGIC-5 page: one 256-word header record per section in the .hed,
the densities line by line, section by section, volume by volume in the .img.

python make_fixtures.py <folder> > truth.tsv   (needs numpy)
Prints, for each pair: name, pixels per line (IYLP), lines (IXLP), sections, IZLP, type, byte order,
and the sha-256 of the .img samples little-endian.
"""
import hashlib, struct, sys
import numpy

folder = sys.argv[1] if len(sys.argv) > 1 else "."
rng = numpy.random.default_rng(23)
DTYPE = {"PACK": "u1", "INTG": "i2", "LONG": "i4", "REAL": "f4", "COMP": "c8", "DBLE": "f8", "LRGE": "i8"}
STAMP = {"<": 33686018, ">": 67372036}


def pair(name, kind, width, lines, sections, izlp=1, order="<", blocks=1, title=b"", values=None):
    dtype = numpy.dtype(DTYPE[kind]).newbyteorder(order)
    if values is None:
        if kind == "COMP":
            values = (rng.random((sections, lines, width)) * 9 - 3) + 1j * (rng.random((sections, lines, width)) * 5 - 2)
        elif kind == "PACK":
            values = rng.integers(0, 256, (sections, lines, width))
        elif kind in ("INTG", "LONG", "LRGE"):
            values = rng.integers(-3000, 3000, (sections, lines, width))
        else:
            values = rng.random((sections, lines, width)) * 7 - 2
    data = numpy.asarray(values).astype(dtype)
    objects = sections // izlp
    hed = bytearray()
    for k in range(sections):
        record = bytearray(1024 * blocks)
        i = lambda word, value: struct.pack_into(order + "i", record, (word - 1) * 4, value)
        f = lambda word, value: struct.pack_into(order + "f", record, (word - 1) * 4, value)
        i(1, k + 1)                        # IMN
        i(2, sections - 1 if k == 0 else 0)  # IFOL
        i(4, blocks)                       # NBLOCKS
        for word, value in zip(range(5, 11), (12, 27, 2026, 13, 14, 15)):
            i(word, value)                 # CMONTH .. CSEC
        i(11, width * lines * dtype.itemsize)  # RSIZE
        i(13, lines)                       # IXLP
        i(14, width)                       # IYLP
        record[56:60] = kind.encode()      # TYPE
        plane = data[k].astype(numpy.complex128 if kind == "COMP" else numpy.float64)
        magnitude = numpy.abs(plane) if kind == "COMP" else plane
        f(18, float(magnitude.mean()))     # AVDENS
        f(19, float(magnitude.std()))      # SIGMA
        f(22, float(magnitude.max()))      # DENSMAX
        f(23, float(magnitude.min()))      # DENSMIN
        record[116:196] = title.ljust(80)[:80]  # NAME
        i(61, izlp)                        # IZLP
        i(62, objects)                     # I4LP
        f(65, 10.0 + k)                    # ALPHA
        i(68, 20200101)                    # IMAVERS
        i(69, STAMP[order])                # REALTYPE
        f(123, 1.5)                        # PIXSIZE
        hed += record
    with open(f"{folder}/{name}.hed", "wb") as out:
        out.write(hed)
    with open(f"{folder}/{name}.img", "wb") as out:
        out.write(data.tobytes())
    little = data.astype(dtype.newbyteorder("<")).tobytes()
    print("\t".join(map(str, [name, width, lines, sections, izlp, kind, "big" if order == ">" else "little", hashlib.sha256(little).hexdigest()])))


pair("stack-real", "REAL", 7, 5, 4, title=b"four made-up particles")
pair("stack-intg", "INTG", 9, 6, 3)
pair("stack-pack", "PACK", 12, 4, 2)
pair("volume-real", "REAL", 6, 6, 8, izlp=4)
pair("stack-long", "LONG", 5, 3, 2)
pair("stack-comp", "COMP", 4, 4, 2)
pair("stack-real-be", "REAL", 7, 5, 3, order=">")
pair("stack-intg-be", "INTG", 3, 8, 2, order=">")
pair("one-pixel", "PACK", 1, 1, 1, values=[[[200]]])
pair("two-blocks", "REAL", 4, 3, 2, blocks=2)
