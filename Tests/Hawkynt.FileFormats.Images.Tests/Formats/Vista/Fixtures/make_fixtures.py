"""Lays out Vista data files and Vista plain files by hand, and prints what each holds by construction.

  python3 make_fixtures.py <folder> > spec-expected.tsv

Columns: file, image (index among the top-level images), repn, bands, rows, columns,
SHA-256 of every sample's number as a little-endian double, band after band, row after row.
"""
import hashlib
import struct
import sys

out = sys.argv[1] if len(sys.argv) > 1 else "."
rows_out = []


def digest(values):
    return hashlib.sha256(struct.pack(f"<{len(values)}d", *values)).hexdigest()


def pack(repn, values):
    if repn == "bit":
        data = bytearray((len(values) + 7) // 8)
        for i, v in enumerate(values):
            if v:
                data[i >> 3] |= 0x80 >> (i & 7)
        return bytes(data)
    code = {"ubyte": "B", "sbyte": "b", "short": "h", "long": "i", "float": "f", "double": "d"}[repn]
    return struct.pack(f">{len(values)}{code}", *values)


def vfile(name, attributes):
    """attributes: list of (name, value); value is str, list (nested), or (type, list, data)."""
    blocks = []
    offset = [0]

    def write_list(items, indent):
        text = "{\n"
        for key, value in items:
            text += "\t" * indent + key + ": "
            if isinstance(value, str):
                plain = value and all(c.isalnum() or c in ".-+_" for c in value)
                text += value if plain else '"' + value.replace('"', '\\"').replace("\n", "\\n\\\n") + '"'
            elif isinstance(value, list):
                text += write_list(value, indent + 1)
            else:
                kind, children, data = value
                if data:
                    children = [("data", str(offset[0])), ("length", str(len(data)))] + children
                    offset[0] += len(data)
                    blocks.append(data)
                text += kind + " " + write_list(children, indent + 1)
            text += "\n"
        return text + "\t" * (indent - 1) + "}"

    head = "V-data 2 " + write_list(attributes, 1) + "\n\f\n"
    with open(f"{out}/{name}", "wb") as f:
        f.write(head.encode("latin-1") + b"".join(blocks))


def image(name, index, repn, bands, rows, cols, values, extra=(), sizes=None):
    rows_out.append(f"{name}\t{index}\t{repn}\t{bands}\t{rows}\t{cols}\t{digest(values)}")
    attrs = list(sizes if sizes is not None else ([("nbands", str(bands))] if bands != 1 else []))
    attrs += [("nrows", str(rows)), ("ncolumns", str(cols)), ("repn", repn)] + list(extra)
    return ("image", attrs, pack(repn, values))


R, C = 5, 7
N = R * C


def ramp(count, step, offset=0, low=0, high=255):
    span = high - low + 1
    return [low + (i * step + offset) % span for i in range(count)]


everything = [
    ("history", [("vmaker", "V1.0 -by hand"), ("note", 'two\nlines and a "quote"')]),
    ("geoinfo", [("dim", ("bundle", [], struct.pack("<8h", 3, R, C, 2, 1, 1, 1, 1))),
                 ("sform", image("all.v", -1, "float", 1, 4, 4, [float(i) for i in range(16)]))]),
    ("ubyte", image("all.v", 0, "ubyte", 2, R, C, ramp(2 * N, 7), [("voxel", "0.2 0.2 0.2")], [("nbands", "2"), ("nframes", "2")])),
    ("mask", image("all.v", 1, "bit", 3, R, C, ramp(3 * N, 5, 1, 0, 1))),
    ("sbyte", image("all.v", 2, "sbyte", 1, R, C, ramp(N, 11, 0, -128, 127))),
    ("short", image("all.v", 3, "short", 1, R, C, ramp(N, 1777, 0, -32768, 32767))),
    ("unsigned", image("all.v", 4, "short", 1, R, C, ramp(N, 777, 3, 0, 32767))),
    ("long", image("all.v", 5, "long", 1, R, C, [i * 99991 - 1700000 for i in range(N)])),
    ("float", image("all.v", 6, "float", 1, R, C, [i * 0.25 - 3.5 for i in range(N)])),
    ("double", image("all.v", 7, "double", 1, R, C, [i * 1.5e10 - 7 for i in range(N)])),
    ("edges", ("edges", [("nrows", "3"), ("ncolumns", "3"), ("nedges", "0"), ("npoints", "0")], b"")),
]
vfile("all.v", everything)

rgb = ramp(3 * N, 23)
vfile("rgb.v", [("image", image("rgb.v", 0, "ubyte", 3, R, C, rgb, [("color_interp", "rgb")], [("nbands", "3"), ("ncolors", "3")]))])
vfile("one.v", [("image", image("one.v", 0, "ubyte", 1, R, C, ramp(N, 3, 1)))])

# Vista plain: comments, line ends anywhere, rounding halves to even and clamping as VConvertImageCopy.
plain = "# made by hand\nubyte 2\n  5 7 # bands rows columns\n"
raw = [(i * 13.5) - 40 for i in range(2 * N)]
plain += "\n".join(" ".join(f"{v:g}" for v in raw[r * C:(r + 1) * C]) for r in range(2 * R)) + "\n"
open(f"{out}/plain.vp", "w").write(plain)
rows_out.append(f"plain.vp\t0\tubyte\t2\t{R}\t{C}\t{digest([min(255.0, max(0.0, float(round(v)))) for v in raw])}")
floats = [i / 3 for i in range(N)]
open(f"{out}/plain-float.vp", "w").write(f"float 1 {R} {C}\n" + " ".join(repr(v) for v in floats) + "\n")
rows_out.append(f"plain-float.vp\t0\tfloat\t1\t{R}\t{C}\t{digest([struct.unpack('f', struct.pack('f', v))[0] for v in floats])}")

print("\n".join(rows_out))
