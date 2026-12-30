"""Writes expected.tsv: what liffile reads of every image of the files in this folder.

usage: python capture_oracle.py  (with numpy, imagecodecs and liffile; captured with liffile 2026.12.12)
A line is file, number of the image, width, height, and the SHA-256 of all its samples, little-endian, in the order of
the pages here: channels first, then the other axes as the XML lists them, floats and 32-bit numbers as 32-bit floats.
"""
import hashlib
from pathlib import Path

import liffile
import numpy

HERE = Path(__file__).parent
FLOATS = ("float16", "float64", "uint32")


def samples(image):
    data, names = image.asarray(), list(image.dims)
    listed = [liffile.liffile.DIMENSION_ID[int(d.get("DimID"))] for d in image.xml_element.findall(".//DimensionDescription")]
    listed = [d for d in listed if d in names and d not in "XY"]
    order = listed[::-1] + [d for d in names if d.startswith("C")] + ["Y", "X"] + ["S"] * ("S" in names)
    data = data.transpose([names.index(d) for d in order])
    height, width = data.shape[-3:-1] if "S" in names else data.shape[-2:]
    return width, height, data.astype("<f4") if data.dtype.name in FLOATS else data


lines = []
for path in sorted(p for p in HERE.rglob("*") if p.suffix in (".lif", ".lof", ".xlef", ".xlif", ".xlcf")):
    try:
        with liffile.LifFile(path) as file:
            for number, image in enumerate(file.images):
                try:
                    width, height, data = samples(image)
                except ValueError as error:
                    print(path.name, number, error)
                    continue
                digest = hashlib.sha256(numpy.ascontiguousarray(data).tobytes()).hexdigest()
                lines.append(f"{path.relative_to(HERE).as_posix()}\t{number}\t{width}\t{height}\t{digest}\n")
    except FileNotFoundError as error:
        print(path.name, error)
(HERE / "expected.tsv").write_text("".join(lines), "utf-8", newline="\n")
