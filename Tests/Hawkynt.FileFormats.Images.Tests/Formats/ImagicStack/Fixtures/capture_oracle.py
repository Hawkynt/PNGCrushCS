"""Writes expected.tsv: what Bio-Formats reads from IMAGIC pairs.

python capture_oracle.py <bfconvert> <truth.tsv or -> <file.hed>... > expected.tsv
Columns: name, pixels per line, lines, sections, IZLP, type, byte order, sha-256 of the .img
samples little-endian, and who agrees with it: "generator" where make_fixtures.py printed the
truth, "bioformats" where every plane Bio-Formats gives has the same bytes. Bio-Formats reads
little-endian PACK, INTG (as unsigned) and REAL with one header record per section.
Needs numpy and tifffile.
"""
import hashlib, os, shutil, struct, subprocess, sys, tempfile
import numpy, tifffile

bfconvert, truth_path, files = sys.argv[1], sys.argv[2], sys.argv[3:]
truth = {}
if truth_path != "-":
    for line in open(truth_path):
        e = line.rstrip("\n").split("\t")
        truth[e[0]] = e[1:]
SIZE = {"PACK": 1, "INTG": 2, "LONG": 4, "REAL": 4, "COMP": 8, "DBLE": 8, "LRGE": 8}

for path in files:
    name = os.path.splitext(os.path.basename(path))[0]
    hed = open(path, "rb").read()
    img = open(os.path.splitext(path)[0] + ".img", "rb").read()
    order = "<" if 0 < struct.unpack_from("<i", hed, 12)[0] < 1000 else ">"
    word = lambda n: struct.unpack_from(order + "i", hed, (n - 1) * 4)[0]
    width, lines, sections, izlp, kind = word(14), word(13), word(2) + 1, max(1, word(61)), hed[56:60].decode()
    size = SIZE[kind]
    data = numpy.frombuffer(img[: width * lines * sections * size], numpy.dtype(f"u{min(size, 8)}" if kind != "COMP" else "u4").newbyteorder(order))
    little = hashlib.sha256(data.astype(data.dtype.newbyteorder("<")).tobytes()).hexdigest()
    row = [name, width, lines, sections, izlp, kind, "big" if order == ">" else "little", little]
    agree = []
    if name in truth:
        if truth[name] != [str(v) for v in row[1:]]:
            print(f"{name}: generator says {truth[name]}, file says {row[1:]}", file=sys.stderr)
            continue
        agree.append("generator")
    with tempfile.TemporaryDirectory() as scratch:
        shutil.copy(path, os.path.join(scratch, "in.hed"))
        shutil.copy(os.path.splitext(path)[0] + ".img", os.path.join(scratch, "in.img"))
        target = os.path.join(scratch, "out.tif")
        run = subprocess.run([bfconvert, "-no-upgrade", "-overwrite", os.path.join(scratch, "in.hed"), target], capture_output=True)
        if run.returncode == 0:
            planes = tifffile.imread(target)
            got = numpy.ascontiguousarray(planes)
            got = got.astype(got.dtype.newbyteorder("<")).tobytes()
            if hashlib.sha256(got).hexdigest() == little:
                agree.append("bioformats")
    print("\t".join(map(str, row + [",".join(agree) or "-"])))
