"""Writes expected.tsv: what the mrc package and Bio-Formats read from DeltaVision files.

python capture_oracle.py <bfconvert> <showinf> <file>... > expected.tsv
Columns: file, columns, rows, sections, pixel type, z, wavelengths, times, image sequence,
byte order, sha-256 of every section in file order (samples little-endian), sha-256 of the
extended header as 4-byte little-endian ints then floats per section, the sha-256 of the plane
Bio-Formats gives for the last z, wavelength and time, and the readers that agree.
Needs numpy below 2 (mrc 0.4 turns byte order round the numpy 1 way), tifffile and mrc 0.4.
"""
import hashlib, os, re, shutil, subprocess, sys, tempfile
import numpy, tifffile
import mrc

bfconvert, showinf, files = sys.argv[1], sys.argv[2], sys.argv[3:]


def sha(data):
    return hashlib.sha256(data).hexdigest()


def little(array):
    return numpy.ascontiguousarray(array).astype(array.dtype.newbyteorder("<")).tobytes()


holder = tempfile.TemporaryDirectory()
for path in files:
    name = os.path.basename(path)
    # Under a .dv name mrc 0.4 lays its 14 named DeltaVision floats over the extended header,
    # whatever NumFloats says; under another name it takes NumIntegers and NumFloats as they are.
    plain = os.path.join(holder.name, name + ".mrc")
    shutil.copy(path, plain)
    m = mrc.Mrc(plain)
    h = m.hdr
    nx, ny, ns = (int(v) for v in h.Num)
    nw, nt = max(1, int(h.NumWaves)), max(1, int(h.NumTimes))
    nz = ns // (nw * nt)
    order = "big" if m.isByteSwapped != (sys.byteorder == "big") else "little"
    sections = numpy.frombuffer(m.d.tobytes()[: nx * ny * ns * m.data.dtype.itemsize], m.data.dtype)
    data = sha(little(sections))
    ext = "-"
    if int(h.NumIntegers) + int(h.NumFloats) > 0 and int(h.next) > 0:
        ext = sha(b"".join(numpy.asarray(m.extInts[k].tolist(), "<i4").tobytes() + numpy.asarray(m.extFloats[k].tolist(), "<f4").tobytes()
                           for k in range(min(ns, len(m.extInts)))))
    seq = int(h.ImgSequence)
    # The section of the last z, wavelength and time, by the IVE formulas.
    iz, iw, it = nz - 1, nw - 1, nt - 1
    section = {0: iz + nz * (it + nt * iw), 1: iw + nw * (iz + nz * it), 2: iz + nz * (iw + nw * it)}[seq]
    # Bio-Formats puts the origin in the lower left corner: the first row of a section is its last.
    plane = sections.reshape(ns, ny, nx)[section][::-1]
    agree = ["mrc"]
    with tempfile.TemporaryDirectory() as scratch:
        source = os.path.join(scratch, "in.dv")
        shutil.copy(path, source)
        info = subprocess.run([showinf, "-no-upgrade", "-nopix", source], capture_output=True, text=True).stdout
        size = {k: int(v) for k, v in re.findall(r"Size([ZCT]) = (\d+)", info)}
        target = os.path.join(scratch, "out.tif")
        run = subprocess.run([bfconvert, "-no-upgrade", "-overwrite", "-z", str(iz), "-channel", str(iw), "-timepoint", str(it), source, target], capture_output=True)
        last = "refused"
        if run.returncode == 0:
            last = sha(little(tifffile.imread(target)))
            if (size.get("Z"), size.get("C"), size.get("T")) == (nz, nw, nt) and last == sha(little(plane)):
                agree.append("bioformats")
    print("\t".join(map(str, [name, nx, ny, ns, int(h.PixelType), nz, nw, nt, seq, order, data, ext, last, ",".join(agree)])))
