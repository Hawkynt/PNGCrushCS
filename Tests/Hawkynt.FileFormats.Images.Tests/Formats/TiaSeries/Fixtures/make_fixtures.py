"""Lays out TIA series files with numpy after the Emispec "Series File Format" with FEI's changes
(as Chris Boothroyd reproduces it).

python make_fixtures.py <folder> > truth.tsv   (needs numpy)
Prints, for each file: name, version, kind (1d/2d), valid elements, total elements, the first
element's width and height, data type, and the sha-256 of every valid element's numbers as stored
(little-endian, rows bottom first), element after element.
"""
import hashlib, struct, sys
import numpy

folder = sys.argv[1] if len(sys.argv) > 1 else "."
rng = numpy.random.default_rng(31)
DTYPE = {1: "<u1", 2: "<u2", 3: "<u4", 4: "<i1", 5: "<i2", 6: "<i4", 7: "<f4", 8: "<f8", 9: "<c8", 10: "<c16"}


def values(dtype, shape):
    if dtype in (9, 10):
        return rng.random(shape) * 50 - 10 + 1j * (rng.random(shape) * 20)
    if dtype in (7, 8):
        return rng.random(shape) * 900 - 100
    info = numpy.iinfo(numpy.dtype(DTYPE[dtype]))
    return rng.integers(max(info.min, -30000), min(info.max, 60000) + 1, shape)


def series(name, version, kind, dtype, shape, dims, valid=None, position=False, gap=0):
    wide = version >= 0x220
    total = int(numpy.prod([d[0] for d in dims]))
    valid = total if valid is None else valid
    elements = [numpy.asarray(values(dtype, shape)).astype(DTYPE[dtype]) for _ in range(valid)]
    offset_char = "<q" if wide else "<i"
    head = struct.pack("<HHHii", 0x4949, 0x0197, version, 0x4122 if kind == "2d" else 0x4120, 0x4142 if position else 0x4152)
    head += struct.pack("<ii", total, valid)
    dim_bytes = b""
    for size, description, units in dims:
        d = description.encode()
        u = units.encode()
        dim_bytes += struct.pack("<iddii", size, 0.5, 2.5e-9, 0, len(d)) + d + struct.pack("<i", len(u)) + u
    header_size = len(head) + (8 if wide else 4) + 4 + len(dim_bytes)
    offset_array = header_size + 7  # a few bytes of nothing before the arrays
    body_at = offset_array + 2 * total * (8 if wide else 4)
    blobs, data_offsets, tag_offsets = b"", [], []
    for k, e in enumerate(elements):
        data_offsets.append(body_at + len(blobs))
        if kind == "2d":
            h, w = e.shape
            blobs += struct.pack("<ddiddihii", 1.0, 0.25, 0, 2.0, 0.5, 0, dtype, w, h)
        else:
            blobs += struct.pack("<ddihi", 100.0, 10.0, 0, dtype, e.shape[0])
        blobs += e.tobytes() + b"\0" * gap
    for k in range(valid):
        tag_offsets.append(body_at + len(blobs))
        blobs += struct.pack("<ii", 0x4142 if position else 0x4152, 1766800000 + k)
        if position:
            blobs += struct.pack("<dd", k * 1e-9, -k * 2e-9)
    data_offsets += [0] * (total - valid)
    tag_offsets += [0] * (total - valid)
    out = head + struct.pack(offset_char, offset_array) + struct.pack("<i", len(dims)) + dim_bytes + b"\xee" * 7
    out += b"".join(struct.pack(offset_char, o) for o in data_offsets + tag_offsets) + blobs
    with open(f"{folder}/{name}", "wb") as f:
        f.write(out)
    first = elements[0]
    h, w = first.shape if kind == "2d" else (1, first.shape[0])
    digest = hashlib.sha256(b"".join(e.tobytes() for e in elements)).hexdigest()
    print("\t".join(map(str, [name, hex(version), kind, valid, total, w, h, dtype, digest])))


series("images-210_1.ser", 0x210, "2d", 7, (6, 9), [(3, "Number", "")])
series("images-220_1.ser", 0x220, "2d", 6, (5, 4), [(2, "Number", "")])
series("uint16-image_1.ser", 0x210, "2d", 2, (8, 8), [(1, "Number", "")])
series("int16-image_1.ser", 0x220, "2d", 5, (3, 7), [(2, "Number", "")], gap=3)
series("uint8-image_1.ser", 0x210, "2d", 1, (4, 5), [(1, "Number", "")])
series("int8-image_1.ser", 0x210, "2d", 4, (4, 5), [(1, "Number", "")])
series("complex-image_1.ser", 0x220, "2d", 9, (4, 4), [(1, "Number", "")])
series("spectra-line_1.ser", 0x220, "1d", 3, (64,), [(5, "Position", "m")], position=True)
series("spectrum-image_1.ser", 0x210, "1d", 6, (32,), [(3, "Y", "m"), (2, "X", "m")], position=True)
series("aborted_1.ser", 0x220, "2d", 8, (3, 3), [(4, "Number", "")], valid=2)

# The .emi beside images-210_1.ser: undocumented binary around an <ObjectInfo> block, as ncempy finds it.
with open(f"{folder}/images-210.emi", "wb") as f:
    f.write(bytes(range(64)) + b"<ObjectInfo><Uuid>00000000-0000-0000-0000-000000000001</Uuid>"
            b"<AcquireDate>Sun Dec 27 12:00:00 2026</AcquireDate><Manufacturer>made up</Manufacturer>"
            b"<ExperimentalConditions><MicroscopeConditions><AcceleratingVoltage>300000</AcceleratingVoltage>"
            b"</MicroscopeConditions></ExperimentalConditions></ObjectInfo>" + bytes(range(32)))
