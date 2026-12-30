"""Writes the made-*.h5 fixtures with libhdf5 through h5py. make_fixtures.py folder"""
import os
import sys

import h5py
import numpy as np
from h5py import h5d, h5p, h5s, h5t, h5z

os.chdir(sys.argv[1])
random = np.random.default_rng(1)
UNLIMITED = h5s.UNLIMITED


def low(file, name, data, maximum=None, chunk=None, setup=None, filetype=None, parts=None):
    """Creates a dataset with what only the low-level interface can set, and writes all of it or some parts."""
    plist = h5p.create(h5p.DATASET_CREATE)
    if chunk:
        plist.set_chunk(chunk)
    if setup:
        setup(plist)
    space = h5s.create_simple(data.shape, maximum)
    made = h5d.create(file.id, name.encode(), filetype or h5t.py_create(data.dtype, logical=1), space, plist)
    if parts is None:
        made.write(h5s.ALL, h5s.ALL, np.ascontiguousarray(data))
    for part in parts or []:
        h5py.Dataset(made)[part] = data[part]


# Every way since 1.10 to index chunks, each with and without filters.
with h5py.File("made-indexes.h5", "w", libver="latest") as f:
    a = random.integers(0, 250, (33, 26), dtype=np.uint8)
    long = (np.arange(5000) % 251).astype(np.uint8).reshape(-1, 1)
    for tag, setup in (("plain", None), ("packed", lambda p: (p.set_shuffle(), p.set_deflate(4)))):
        low(f, "fixed_" + tag, a, (33, 26), (10, 7), setup)
        low(f, "fixed_paged_" + tag, a, (100, 60), (2, 2), setup, parts=[np.s_[0:8, :], np.s_[20:33, 5:20]])
        low(f, "grow_first_" + tag, a, (UNLIMITED, 26), (3, 5), setup)
        low(f, "grow_last_" + tag, a, (40, UNLIMITED), (3, 5), setup)
        low(f, "grow_paged_" + tag, long, (UNLIMITED, 1), (1, 1), setup, parts=[np.s_[0:3], np.s_[4000:4500]])
        low(f, "grow_both_" + tag, a, (UNLIMITED, UNLIMITED), (5, 4), setup)
        low(f, "single_" + tag, a, (33, 26), (33, 26), setup)
    low(f, "implicit", a, (33, 26), (10, 11), lambda p: p.set_alloc_time(h5d.ALLOC_TIME_EARLY))
    low(f, "never_written", a, (33, 26), (10, 11), lambda p: p.set_fill_value(np.array(7, np.uint8)), parts=[])

# Every filter of the library, and LZF.
with h5py.File("made-filters.h5", "w") as f:
    for kind in "i1 u1 i2 u2 i4 u4 i8 u8 >i2 >u4 f4 f8 >f4 >f8".split():
        dtype = np.dtype(kind)
        isfloat = dtype.kind == "f"
        a = random.normal(100, 20, (12, 10)).astype(dtype) if isfloat else random.integers(3, 120, (12, 10)).astype(dtype)
        name = kind.replace(">", "be_")
        f.create_dataset("scale_" + name, data=a, chunks=(7, 7), scaleoffset=3 if isfloat else 0)
        f.create_dataset("scale_fill_" + name, data=a, chunks=(7, 7), scaleoffset=3 if isfloat else 0, fillvalue=a.flat[5])
        f.create_dataset("packed_" + name, data=a, chunks=(7, 7), shuffle=True, fletcher32=True, compression="gzip")
        f.create_dataset("lzf_" + name, data=np.sort(a, None).reshape(a.shape), chunks=(7, 7), shuffle=True, compression="lzf")
        narrow = h5t.py_create(dtype, logical=1).copy()
        if not isfloat:
            narrow.set_precision(dtype.itemsize * 8 - 3)
            narrow.set_offset(1)
        low(f, "nbit_" + name, a, chunk=(7, 7), filetype=narrow, setup=lambda p: p.set_filter(5, h5z.FLAG_MANDATORY, ()))
        for option, tag in ((32, "nn"), (4, "ec")):
            low(f, f"szip_{tag}_{name}", a, chunk=(8, 10), setup=lambda p, o=option: p.set_szip(o, 8))
    f.create_dataset("scale_constant", data=np.full((20, 20), 7, np.int32), chunks=(9, 9), scaleoffset=0)
    f.create_dataset("scale_wide", data=random.integers(-2**62, 2**62, (9, 9)), chunks=(5, 5), scaleoffset=0)

# An attribute that is too large for a header.
with h5py.File("made-huge.h5", "w", libver="latest") as f:
    f.attrs["huge"] = (np.arange(70000) % 251).astype(np.uint8)

# Types and groups, in the old and the new form.
for form in ("earliest", "latest"):
    with h5py.File(f"made-{form}.h5", "w", libver=form, userblock_size=512) as f:
        for i in range(150 if form == "earliest" else 400):
            f.create_group(f"many/member{i:04d}_{'x' * (i % 29)}")
        order = f.create_group("order", track_order=True)
        for name in "zeta alpha mid".split():
            order.create_dataset(name, data=np.arange(6).reshape(2, 3))
        if form == "latest":
            for i in range(300):
                order["mid"].attrs[f"attribute{i}"] = np.arange(i % 20)
        f.create_dataset("half", data=random.normal(0, 5, (4, 6)).astype("f2"))
        f.create_dataset("complex", data=(random.normal(0, 5, (4, 6)) + 1j).astype("c8"))
        f.create_dataset("truth", data=random.integers(0, 2, (4, 6)).astype(bool))
        f.create_dataset("color", data=random.integers(0, 255, (6, 5, 3), dtype=np.uint8))
        record = [("red", "u1"), ("pair", "f8", (2,)), ("deep", [("a", ">i4"), ("b", "u2")])]
        f.create_dataset("records", data=np.frombuffer(random.integers(0, 60, 12 * 23, dtype=np.uint8).tobytes(), record).reshape(3, 4))
        f.create_dataset("tables", data=np.zeros(3, [("a", "u1"), ("picture", "u2", (4, 5))]))
        f.create_dataset("words", data=["one", "", "drei"], dtype=h5py.string_dtype())
        f.attrs["word"] = "Größe"
        f["points"] = np.array([f["half"].ref, f["order"].ref], dtype=h5py.ref_dtype)
        f["regions"] = np.array([f["half"].regionref[1:3, 2:5]], dtype=h5py.regionref_dtype)
        f["type"] = np.dtype("<i4")
        f["soft"] = h5py.SoftLink("/order/mid")
        f["external"] = h5py.ExternalLink("other.h5", "/b")
        f["again"] = f["half"]
        f["many/loop"] = f["/"]
