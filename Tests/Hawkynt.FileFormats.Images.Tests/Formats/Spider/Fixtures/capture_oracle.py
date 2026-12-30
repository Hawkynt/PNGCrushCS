"""Checks what Bio-Formats and Pillow read from SPIDER files against what make_fixtures.py put in,
and writes expected.tsv: the lines of truth.tsv with the readers that agree, and a line for every
file not made there with what the readers read.

python capture_oracle.py <bfconvert> truth.tsv <file>... > expected.tsv
Columns: file, columns, rows, slices, images, IFORM, byte order, sha-256 of every number as
little-endian float32 image after image, the readers that read exactly that. Needs numpy,
tifffile and Pillow.
"""
import hashlib, os, shutil, struct, subprocess, sys, tempfile
import numpy, tifffile
from PIL import Image

bfconvert, truth_path, files = sys.argv[1], sys.argv[2], sys.argv[3:]
truth = {line.split("\t")[0]: line.rstrip("\n").split("\t") for line in open(truth_path)}


def digest(planes):
    return hashlib.sha256(b"".join(numpy.asarray(p, "<f4").tobytes() for p in planes)).hexdigest()


def bioformats(path, irec_as_rows=False):
    with tempfile.TemporaryDirectory() as scratch:
        source = os.path.join(scratch, "in.spi")  # Bio-Formats knows SPIDER only by .spi
        data = bytearray(open(path, "rb").read())
        if irec_as_rows:
            # Bio-Formats 9.0.0 takes an IREC other than NY (or a plane's bytes over 4, plus 1) to mean a
            # header before every slice, which IREC = LABREC + NY * NZ, as the SPIDER documentation and
            # EMAN2 have it, always is. Given NY there, it reads the numbers where the documentation has them.
            order = ">" if data[0] in (0x3F, 0x40, 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x47) else "<"
            data[8:12] = struct.pack(order + "f", struct.unpack(order + "f", data[4:8])[0])
        open(source, "wb").write(data)
        target = os.path.join(scratch, "out.ome.tif")
        if subprocess.run([bfconvert, "-no-upgrade", "-overwrite", source, target], capture_output=True).returncode:
            return None
        with tifffile.TiffFile(target) as tif:
            data = tif.series[0].asarray()
        return digest(data.reshape(-1, data.shape[-1]))


def pillow(path):
    try:
        with Image.open(path) as im:
            count = getattr(im, "n_frames", 1)
        frames = []
        for k in range(count):
            # Pillow 12 forgets the frame count after the first seek, so every frame from a fresh open.
            with Image.open(path) as im:
                if k:
                    im.seek(k)
                frames.append(numpy.asarray(im, numpy.float32))
        return digest(frames)
    except Exception:
        return None


for path in files:
    name = os.path.basename(path)
    read = {"bioformats": bioformats(path), "pillow": pillow(path), "bioformats-irec": bioformats(path, True)}
    if name in truth:
        line = truth[name]
        agree = [k for k, v in read.items() if v == line[7]]
    else:
        data = open(path, "rb").read(108)
        order = ">" if struct.unpack(">f", data[:4])[0] >= 1 and struct.unpack(">f", data[:4])[0] == int(struct.unpack(">f", data[:4])[0]) else "<"
        w = struct.unpack(order + "27f", data)
        reference = read["pillow"] or read["bioformats-irec"] or read["bioformats"]
        line = [name, int(w[11]), int(w[1]), int(w[0]), int(w[25]) if w[23] else 1, int(w[4]), "big" if order == ">" else "little", reference]
        agree = [k for k, v in read.items() if v == reference]
    print("\t".join(map(str, line[:8] + [",".join(agree) or "none"])))
