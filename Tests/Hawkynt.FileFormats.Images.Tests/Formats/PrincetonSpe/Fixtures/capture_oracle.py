"""Writes expected.tsv: what imageio, spexread and Bio-Formats read from SPE files.

python capture_oracle.py <bfconvert> <truth.tsv or -> <file>... > expected.tsv
Columns: file, header version, datatype, frames, regions as WxH joined by '+', sha-256 of every
region of every frame (frame after frame, region after region, samples little-endian), and the
readers whose frames have that sha-256. The truth make_fixtures.py printed, where given, is the
reference ("generator"); otherwise the first reader that reads the file, spexread before imageio
and Bio-Formats, which read only the first region.
Needs numpy, imageio, spexread and tifffile.
"""
import hashlib, os, shutil, struct, subprocess, sys, tempfile, warnings
import numpy, tifffile
import imageio.v3 as iio
import spexread

warnings.simplefilter("ignore")
bfconvert, truth_path, files = sys.argv[1], sys.argv[2], sys.argv[3:]
truth = {}
if truth_path != "-":
    for line in open(truth_path):
        e = line.rstrip("\n").split("\t")
        truth[e[0]] = (int(e[3]), e[4], e[5])


def sha(arrays):
    return hashlib.sha256(b"".join(numpy.ascontiguousarray(a).astype(a.dtype.newbyteorder("<")).tobytes() for a in arrays)).hexdigest()


def by_imageio(path):
    frames = iio.imread(path, index=..., plugin="SPE")
    return len(frames), f"{frames.shape[2]}x{frames.shape[1]}", sha(frames)


def by_spexread(path):
    regions = spexread.read_spe_file(path, as_dataset=False)
    if not regions:
        raise ValueError("no regions")
    count = regions[0].shape[0]
    shapes = "+".join(f"{r.shape[2]}x{r.shape[1]}" for r in regions)
    return count, shapes, sha([r.values[k] for k in range(count) for r in regions])


def by_bioformats(path):
    with tempfile.TemporaryDirectory() as scratch:
        source = os.path.join(scratch, "in.spe")
        shutil.copy(path, source)
        target = os.path.join(scratch, "out.tif")
        subprocess.run([bfconvert, "-no-upgrade", "-overwrite", source, target], capture_output=True, check=True)
        frames = tifffile.imread(target)
        if frames.ndim == 2:
            frames = frames[None]
        return len(frames), f"{frames.shape[2]}x{frames.shape[1]}", sha(frames)


for path in files:
    name = os.path.basename(path)
    with open(path, "rb") as f:
        head = f.read(4100)
    version = struct.unpack_from("<f", head, 1992)[0]
    datatype = struct.unpack_from("<h", head, 108)[0]
    found = {}
    # spexread first: it alone reads the regions of an SPE 3.0 footer; the others read the first region.
    for reader, read in (("spexread", by_spexread), ("imageio", by_imageio), ("bioformats", by_bioformats)):
        try:
            found[reader] = read(path)
        except Exception:
            pass
    if name in truth:
        reference, agree = truth[name], ["generator"]
    elif found:
        reference, agree = next(iter(found.values())), []
    else:
        print(f"{name}: nobody reads it", file=sys.stderr)
        continue
    agree += [r for r, v in found.items() if v == reference]
    print("\t".join(map(str, [name, f"{version:.1f}", datatype, reference[0], reference[1], reference[2], ",".join(agree)])))
