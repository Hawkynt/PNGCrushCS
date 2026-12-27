"""Makes the DeltaVision fixtures with the writer of the mrc package (Talley Lambert, BSD-3),
which writes the Priism/IVE header DeltaVision uses. One big-endian copy is turned around by hand
after the IVE header table (priism_mrc_header.html).

python make_fixtures.py <folder>   (needs numpy and mrc 0.4)
"""
import struct, sys
import numpy
import mrc
import mrc.mrc

folder = sys.argv[1] if len(sys.argv) > 1 else "."
rng = numpy.random.default_rng(7)


def write(name, sections, nz, nw, nt, sequence, ints=0, floats=0, waves=(), title=None, extra=None):
    m = mrc.Mrc2(f"{folder}/{name}", mode="w")
    m.initHdrForArr(sections, "z")
    m.hdr.NumWaves, m.hdr.NumTimes, m.hdr.ImgSequence = nw, nt, sequence
    for k, wave in enumerate(waves):
        m.hdr.wave[k] = wave
    m.hdr.d[:3] = (0.1, 0.1, 0.25)
    if title:
        mrc.mrc.setTitle(m.hdr, title)
    for key, value in (extra or {}).items():
        setattr(m.hdr, key, value)
    if ints or floats:
        m.makeExtendedHdr(ints, floats)
        for k in range(len(m.extInts)):
            m.extInts[k] = numpy.arange(ints) + 100 * k
            m.extFloats[k] = numpy.arange(floats) * 0.5 + k
    m.writeHeader()
    if ints or floats:
        m.writeExtHeader()
    # From the first section on: mrc 0.4 fills only whole sections of the extended header it
    # rounded up to 1 KiB, and would put the samples straight behind them.
    m.writeStack(sections, 0)
    m.close()


# 2 wavelengths x 3 z x 2 times, unsigned words, ZTW, with an extended header of 8 ints and 32 floats.
write("ztw-uint16.dv", rng.integers(0, 4096, (12, 6, 7), dtype=numpy.uint16), 3, 2, 2, 0, 8, 32, (525, 632), "made-up ZTW")
# Signed words interleaved WZT, 3 wavelengths x 2 z.
write("wzt-int16.dv", rng.integers(-3000, 3000, (6, 5, 4), dtype=numpy.int16), 2, 3, 1, 1, 2, 4, (457, 528, 617))
# Fractions ZWT, 2 z x 2 waves x 2 times.
write("zwt-float.dv", rng.standard_normal((8, 4, 5)).astype(numpy.float32) * 50, 2, 2, 2, 2)
# Bytes, 32-bit whole numbers and complex numbers, one section each.
write("uint8.dv", rng.integers(0, 256, (1, 3, 9), dtype=numpy.uint8), 1, 1, 1, 0)
write("int32.dv", rng.integers(-100000, 100000, (2, 3, 3), dtype=numpy.int32), 2, 1, 1, 0)
write("complex.dv", (rng.standard_normal((1, 4, 3)) + 1j * rng.standard_normal((1, 4, 3))).astype(numpy.complex64), 1, 1, 1, 0)
# Five wavelengths, the most the header has minimums and maximums for.
write("five-waves.dv", rng.integers(0, 60000, (5, 2, 3), dtype=numpy.uint16), 1, 5, 1, 1, 0, 0, (400, 450, 500, 550, 600))

# The ZTW file turned big-endian: every header field by its type, the extended header and the samples.
data = bytearray(open(f"{folder}/ztw-uint16.dv", "rb").read())
layout = "<10i6f3i3f2ihhi24s4h6f6h2f2h3f6h3fi800s"
fields = struct.unpack(layout, data[:1024])
data[:1024] = struct.pack(">" + layout[1:], *fields)
nxt = fields[23]
ext = numpy.frombuffer(bytes(data[1024:1024 + nxt]), "<u4").astype(">u4").tobytes()
data[1024:1024 + nxt] = ext
data[1024 + nxt:] = numpy.frombuffer(bytes(data[1024 + nxt:]), "<u2").astype(">u2").tobytes()
open(f"{folder}/ztw-uint16-be.dv", "wb").write(data)
