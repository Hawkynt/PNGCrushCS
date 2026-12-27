"""Lays out SPE fixtures with numpy after Teledyne Princeton Instruments' "SPE 3.0 File Format
Specification" (4411-0140 Issue 4, 2019): the 4100-byte header, frames of regions with their
metadata, and the XML footer; Appendix A for the SPE 2.x header fields.

python make_fixtures.py <folder> > truth.tsv   (needs numpy)
Prints, for each file, what it put in: file, version, datatype, frames, regions as WxH joined
by '+', and the sha-256 of every region of every frame (frame after frame, region after region,
little-endian), without metadata or padding.
"""
import hashlib, struct, sys
import numpy

folder = sys.argv[1] if len(sys.argv) > 1 else "."
rng = numpy.random.default_rng(11)
NS = "http://www.princetoninstruments.com/spe/2009"
DATATYPE = {"<f4": 0, "<i4": 1, "<i2": 2, "<u2": 3, "<f8": 5, "u1": 6, "<u4": 8}
PIXEL_FORMAT = {"<u2": "MonochromeUnsigned16", "<u4": "MonochromeUnsigned32", "<f4": "MonochromeFloating32"}


def header(version, dtype, xdim, ydim, frames, xml_offset=0, legacy=True):
    h = bytearray(4100)
    struct.pack_into("<f", h, 1992, version)
    struct.pack_into("<Q", h, 678, xml_offset)
    struct.pack_into("<h", h, 108, DATATYPE[dtype])
    if legacy:
        struct.pack_into("<H", h, 42, xdim)
        struct.pack_into("<H", h, 656, ydim)
        struct.pack_into("<i", h, 1446, frames)
        struct.pack_into("<H", h, 6, xdim)
        struct.pack_into("<H", h, 18, ydim)
        struct.pack_into("<h", h, 34, -1)
        struct.pack_into("<i", h, 664, -1)
        struct.pack_into("<h", h, 658, 1)
        struct.pack_into("<i", h, 2996, 0x01234567)
        struct.pack_into("<h", h, 4098, 0x5555)
        # The date and the local and UTC times of the experiment (Appendix A), as WinSpec writes them.
        h[20:29] = b"27Dec2026"
        h[172:178] = b"120000"
        h[179:185] = b"110000"
        # One region of interest covering the frame: NumROI, then startx, endx, groupx, starty, endy, groupy.
        struct.pack_into("<h6H", h, 1510, 1, 0, xdim - 1, 1, 0, ydim - 1, 1)
    return h


def truth(name, version, dtype, frames, regions):
    digest = hashlib.sha256(b"".join(r.astype(dtype).tobytes() for frame in frames for r in frame)).hexdigest()
    shapes = "+".join(f"{r.shape[1]}x{r.shape[0]}" for r in frames[0])
    print("\t".join(map(str, [name, version, DATATYPE[dtype], len(frames), shapes, digest])))


def spe2(name, dtype, width, height, count, claimed=None, version=2.5):
    frames = [[(rng.random((height, width)) * 200 - (50 if dtype[-2] in "if" else 0)).astype(dtype)] for _ in range(count)]
    with open(f"{folder}/{name}", "wb") as out:
        out.write(header(version, dtype, width, height, claimed or count))
        for frame in frames:
            out.write(frame[0].tobytes())
    truth(name, version, dtype, frames, None)


def spe3(name, dtype, regions, count, meta=(), legacy=True, extra_xml=""):
    item = numpy.dtype(dtype).itemsize
    frames = [[(rng.random((h, w)) * 60000).astype(dtype) for (w, h) in regions] for _ in range(count)]
    size = sum(w * h * item for (w, h) in regions)
    stride = size + 8 * len(meta)
    blocks = "".join(f'<DataBlock type="Region" calibrations="{k + 3}" count="1" width="{w}" height="{h}" size="{w * h * item}" stride="{w * h * item}" />'
                     for k, (w, h) in enumerate(regions))
    # Where each region lies on the sensor, as LightField writes it (Chapter 4).
    mappings = "".join(f'<SensorMapping id="{k + 3}" x="0" y="{20 * k}" width="{w}" height="{h}" xBinning="1" yBinning="1" />'
                       for k, (w, h) in enumerate(regions))
    calibrations = (f'<Calibrations><SensorInformation id="2" orientation="Normal" width="{max(w for w, _ in regions)}" height="{20 * len(regions) + 20}" />'
                    f'{mappings}</Calibrations>')
    meta_attr = ' metaFormat="1"' if meta else ""
    meta_xml = ""
    if meta:
        parts = "".join(f'<TimeStamp event="{e}" type="Int64" bitDepth="64" resolution="1000000" absoluteTime="2026-12-27T12:00:00.0000000+01:00" />'
                        if e.startswith("Exposure") else '<FrameTrackingNumber type="Int64" bitDepth="64" />' for e in meta)
        meta_xml = f'<MetaFormat><MetaBlock id="1">{parts}</MetaBlock></MetaFormat>'
    xml = (f'<?xml version="1.0" encoding="utf-8"?><SpeFormat version="3.0" xmlns="{NS}"><DataFormat>'
           f'<DataBlock type="Frame" count="{count}" pixelFormat="{PIXEL_FORMAT[dtype]}" size="{size}" stride="{stride}"{meta_attr}>'
           f'{blocks}</DataBlock></DataFormat>{meta_xml}{calibrations}{extra_xml}</SpeFormat>').encode("utf-8")
    offset = 4100 + stride * count
    w0, h0 = regions[0]
    with open(f"{folder}/{name}", "wb") as out:
        out.write(header(3.0, dtype, w0, h0, count, offset, legacy))
        for k, frame in enumerate(frames):
            for r in frame:
                out.write(r.tobytes())
            for m, e in enumerate(meta):
                out.write(struct.pack("<q", 1000 * k + m * 7))
        out.write(xml)
    truth(name, "3.0", dtype, frames, regions)


spe2("spe2-uint16.spe", "<u2", 32, 24, 3)
spe2("spe2-float.spe", "<f4", 7, 5, 2)
spe2("spe2-int32.spe", "<i4", 6, 4, 1)
spe2("spe2-int16.spe", "<i2", 9, 2, 2)
spe2("spe2-double.spe", "<f8", 3, 3, 1)
spe2("spe2-uint8.spe", "u1", 11, 3, 2)
spe2("spe2-uint32.spe", "<u4", 4, 4, 1)
# NumFrames says five; the file holds three, as some software writes it.
spe2("spe2-claims-five.spe", "<u2", 8, 6, 3, claimed=5)
# The single region of LightField, with the header fields SPE 2.x readers need.
spe3("spe3-uint16.spe", "<u2", [(16, 12)], 2)
spe3("spe3-float.spe", "<f4", [(5, 7)], 1)
# Two regions, frame time stamps and a frame tracking number after each frame; no 2.x fields.
spe3("spe3-two-regions.spe", "<u4", [(10, 4), (3, 6)], 3, meta=("ExposureStarted", "ExposureEnded", "FrameTrackingNumber"), legacy=False,
     extra_xml='<GeneralInformation><FileInformation created="2026-12-27T12:00:00+01:00" /></GeneralInformation>')
