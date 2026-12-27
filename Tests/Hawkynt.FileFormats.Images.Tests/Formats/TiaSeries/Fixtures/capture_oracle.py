"""Writes expected.tsv: what ncempy and RosettaSciIO read from TIA series files.

python capture_oracle.py <truth.tsv or -> <file.ser>... > expected.tsv
Columns: name, version, kind, valid elements, total elements, first width, first height, data
type, sha-256 of every valid element's numbers as stored (rows bottom first), element after
element, and who agrees: "generator" where make_fixtures.py printed the truth, then the readers.
Both readers flip the rows of an image, so their arrays are flipped back before hashing.
Needs numpy, ncempy and rosettasciio.
"""
import hashlib, os, struct, sys, warnings
import numpy
from ncempy.io import ser
from rsciio.tia import file_reader

warnings.simplefilter("ignore")
truth_path, files = sys.argv[1], sys.argv[2:]
truth = {}
if truth_path != "-":
    for line in open(truth_path):
        e = line.rstrip("\n").split("\t")
        truth[e[0]] = e


def stored(array, is_image):
    return numpy.flipud(array) if is_image else array


def by_ncempy(path):
    s = ser.fileSER(path)
    try:
        image = s.head["DataTypeID"] == 0x4122
        return [d for d, _ in (s.getDataset(k) for k in range(s.head["ValidNumberElements"]))], image
    finally:
        del s


def by_rsciio(path, valid, image, shape):
    data = numpy.asarray(file_reader(path)[0]["data"])
    return list(data.reshape(-1, *shape)[:valid]) if shape else None


for path in files:
    name = os.path.basename(path)
    raw = open(path, "rb").read()
    version = struct.unpack_from("<H", raw, 4)[0]
    kind, = struct.unpack_from("<i", raw, 6)
    total, valid = struct.unpack_from("<ii", raw, 14)
    image = kind == 0x4122
    readers = {}
    try:
        readers["ncempy"] = by_ncempy(path)[0]
    except Exception as e:
        print(f"{name}: ncempy {type(e).__name__} {e}", file=sys.stderr)
    try:
        data = numpy.asarray(file_reader(path)[0]["data"])
        shape = data.shape[-2:] if image else data.shape[-1:]
        readers["rsciio"] = list(data.reshape(-1, *shape)[:valid])
    except Exception as e:
        print(f"{name}: rsciio {type(e).__name__} {e}", file=sys.stderr)
    if not readers:
        continue
    digests = {r: hashlib.sha256(b"".join(numpy.ascontiguousarray(stored(d, image)).tobytes() for d in ds)).hexdigest() for r, ds in readers.items()}
    first = next(iter(readers.values()))[0]
    h, w = first.shape if image else (1, first.shape[0])
    type_code = {"u1": 1, "u2": 2, "u4": 3, "i1": 4, "i2": 5, "i4": 6, "f4": 7, "f8": 8, "c8": 9, "c16": 10}[first.dtype.str[1:]]
    row = [name, hex(version), "2d" if image else "1d", valid, total, w, h, type_code, next(iter(digests.values()))]
    agree = []
    if name in truth:
        if truth[name] != [str(v) for v in row]:
            print(f"{name}: generator {truth[name]} readers {row}", file=sys.stderr)
            continue
        agree.append("generator")
    agree += [r for r, d in digests.items() if d == row[-1]]
    print("\t".join(map(str, row + [",".join(agree)])))
