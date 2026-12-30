"""Writes expected.tsv: what is in every MINC file (.mnc, .mnc2) of the given directories.

usage: capture_oracle.py <minctoraw> <directory>... > expected.tsv        (needs nibabel, h5py, netCDF4 and numpy)

The stored voxels come from the netCDF and HDF5 libraries, their real values from the rule of libminc. The script stops
where nibabel, or libminc's own minctoraw, reads other values, or nibabel another place, from a file it opens.
Columns: name, image, version, type, dimensions with their lengths, "nibabel" and "minctoraw" where they agreed, how many
voxels are outside the valid range, SHA-256 of all real values as little-endian doubles (0 where outside), and the matrix
from voxel to world with the columns of x, y and z. Everything smaller than the full image (image/1 and on) and complex
numbers, whose magnitude is given in single precision, is read by the HDF5 library alone.
"""

import hashlib
import pathlib
import subprocess
import sys
import warnings

import h5py
import netCDF4
import nibabel
import numpy

COSINES = {"xspace": (1, 0, 0), "yspace": (0, 1, 0), "zspace": (0, 0, 1)}


def text(value):
    return value.decode() if isinstance(value, bytes) else str(value)


def classic(path):
    file = netCDF4.Dataset(path)
    file.set_auto_maskandscale(False)
    image = file["image"]
    voxels = image[...]
    unsigned = getattr(image, "signtype", "unsigned" if voxels.dtype.itemsize == 1 else "signed__") == "unsigned"
    if voxels.dtype.kind == "i" and unsigned:
        voxels = voxels.view(voxels.dtype.str.replace("i", "u"))
    attributes = {name: dict(file[name].__dict__) for name in image.dimensions if name in file.variables}
    limits = [(numpy.asarray(file[n][...]), list(file[n].dimensions)) if n in file.variables else None for n in ("image-min", "image-max")]
    yield "image", voxels, list(image.dimensions), getattr(image, "valid_range", None), limits, attributes, True


def hierarchical(path):
    file = h5py.File(path)
    root = file["minc-2.0"]
    full = root["image/0/image"]
    names = text(full.attrs["dimorder"]).split(",")[:full.ndim]
    attributes = {name: {k: root["dimensions"][name].attrs[k] for k in root["dimensions"][name].attrs} for name in names if name in root["dimensions"]}
    kind = text(root.attrs.get("class", b"real___"))
    for level in sorted(root["image"], key=int):
        group = root["image"][level]
        limits = []
        for name in ("image-min", "image-max"):
            if name not in group:
                limits.append(None)
                continue
            order = text(group[name].attrs.get("dimorder", ",".join(names))).split(",")[:group[name].ndim]
            limits.append((group[name][()], order))
        yield "image" if level == "0" else "image/" + level, group["image"][()], names, full.attrs.get("valid_range"), limits, attributes, kind == "real___"


def reals(voxels, names, valid, limits, is_real):
    """libminc's rule: the valid range of the stored numbers is spread over image-min to image-max of their slice."""
    names = list(names)
    if voxels.dtype.names == ("real", "imag"):
        real = numpy.hypot(voxels["real"].astype("f8"), voxels["imag"].astype("f8"))
        # Programs calculate the last digit differently.
        return real.astype("f4").astype("f8"), numpy.ones(real.shape, bool), voxels.dtype["real"], names
    if voxels.dtype.names:
        voxels = numpy.stack([voxels[n] for n in voxels.dtype.names], -1)
        names.append("vector_dimension")
    kind = voxels.dtype
    numbers = voxels.astype("f8")
    whole = kind.kind in "iu"
    low, high = (float(v) for v in (valid if valid is not None and len(valid) == 2 else
                                    (numpy.iinfo(kind).min, numpy.iinfo(kind).max) if whole else (-numpy.finfo(kind).max, numpy.finfo(kind).max)))
    if kind.itemsize == 4 and not whole:
        low, high = float(numpy.float32(low)), float(numpy.float32(high))
    inside = (numbers >= low) & (numbers <= high) if low < high or whole else ~numpy.isnan(numbers)
    if whole and is_real:
        def spread(limit, default):
            if limit is None:
                return default
            values, order = limit
            shape = [1] * numbers.ndim
            for name, length in zip(order, numpy.shape(values)):
                shape[names.index(name)] = length
            return numpy.asarray(values, "f8").reshape(shape)
        least, most = spread(limits[0], 0.0), spread(limits[1], 1.0)
        slope = (most - least) / (high - low)
        numbers = numbers * slope + (least - low * slope)
    return numbers, inside, kind, names


def matrix(names, attributes):
    result = numpy.eye(4)
    for column, name in enumerate(("xspace", "yspace", "zspace")):
        if name not in names:
            continue
        told = attributes.get(name, {})
        cosines = numpy.array(told.get("direction_cosines", COSINES[name]), "f8")
        cosines /= numpy.sqrt((cosines ** 2).sum())
        result[:3, column] = cosines * float(told.get("step", 1))
        result[:3, 3] += cosines * float(told.get("start", 0))
    return result


def nibabel_agrees(path, real, inside, names, place):
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("ignore")
            # nibabel goes by the name of a file, and does not know .mnc2.
            image = (nibabel.Minc2Image.from_file_map({"image": nibabel.FileHolder(path)}) if path.endswith("2") else nibabel.load(path))
            values = numpy.asanyarray(image.dataobj).astype("f8")
    except Exception:
        return False
    assert values.shape == real.shape and numpy.array_equal(values[inside], real[inside]), path
    order = [("xspace", "yspace", "zspace").index(n) for n in names if n.endswith("space")]
    ours = numpy.column_stack([place[:, order], place[:, 3]])
    # nibabel takes direction cosines that are no unit vectors as they are.
    lengths = numpy.linalg.norm(image.affine[:3, :3], axis=0) / numpy.linalg.norm(ours[:3, :3], axis=0)
    assert not numpy.allclose(lengths, 1) or numpy.allclose(image.affine, ours, atol=1e-9), path
    return True


def minctoraw_agrees(tool, path, real, inside):
    done = subprocess.run([tool, "-double", "-normalize", path], capture_output=True)
    if done.returncode or len(done.stdout) != real.size * 8:
        return False
    values = numpy.frombuffer(done.stdout, "f8").reshape(real.shape)
    span = numpy.ptp(real[inside]) or 1
    if not numpy.allclose(values[inside], real[inside], rtol=0, atol=span * 1e-9):
        raise AssertionError(path, numpy.abs(values - real)[inside].max())
    return True


for folder in sys.argv[2:]:
    for path in sorted(pathlib.Path(folder).glob("*.mnc*")):
        path = str(path)
        with open(path, "rb") as start:
            version = 1 if start.read(3) == b"CDF" else 2
        for name, voxels, dimensions, valid, limits, attributes, is_real in (classic if version == 1 else hierarchical)(path):
            real, inside, kind, names = reals(voxels, dimensions, valid, limits, is_real)
            place = matrix(names, attributes)
            whole_file = name == "image" and voxels.dtype.names is None
            told = whole_file and nibabel_agrees(path, real, inside, names, place), whole_file and is_real and minctoraw_agrees(sys.argv[1], path, real, inside)
            values = numpy.where(inside, real, 0.0) + 0.0
            print(pathlib.Path(path).name, name, version, kind.name, ",".join("%s=%d" % p for p in zip(names, real.shape)),
                  "nibabel" if told[0] else "-", "minctoraw" if told[1] else "-", int((~inside).sum()),
                  hashlib.sha256(values.astype("<f8").tobytes()).hexdigest(), " ".join(repr(float(v)) for v in place[:3].ravel()), sep="\t")
