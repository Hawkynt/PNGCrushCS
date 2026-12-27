"""Writes expected.json: what Bio-Formats' showinf and bfconvert read from each LIFF file, one entry a series.

usage: BFTOOLS=<bftools folder> python capture_oracle.py  (in this folder, with tifffile and numpy installed;
tested with bftools 9.0.0, tifffile 2026.12.12 and numpy 2.x)
Each series is converted to TIFF on its own; the samples of all its planes are hashed as tifffile reads them, 16-bit
samples little-endian, RGB interleaved, indexed planes as their indices.
"""
import hashlib
import json
import os
import re
import subprocess
import tempfile
from pathlib import Path

import numpy
import tifffile

HERE = Path(__file__).parent
TOOLS = os.environ["BFTOOLS"]


def little(array):
    return numpy.ascontiguousarray(array.astype(array.dtype.newbyteorder("<"))).tobytes()


def interleaved(page):
    # Bio-Formats writes RGB planes of version 2 files planar; hash them interleaved like the others.
    array = page.asarray()
    return numpy.moveaxis(array, 0, -1) if page.planarconfig == 2 else array


result = {}
for path in sorted(HERE.glob("*.liff")):
    info = subprocess.run([f"{TOOLS}/showinf", "-nopix", "-no-upgrade", str(path)], capture_output=True, text=True, check=True).stdout
    series = []
    for block in re.split(r"\nSeries #\d+ :\n", info)[1:]:
        fields = dict(line.strip().split(" = ", 1) for line in block.splitlines() if " = " in line and line.startswith("\t"))
        series.append({"imageCount": int(fields["Image count"]), "width": int(fields["Width"]), "height": int(fields["Height"]),
                       "pixelType": fields["Pixel type"], "rgb": fields["RGB"]})
    with tempfile.TemporaryDirectory() as folder:
        for number, entry in enumerate(series):
            subprocess.run([f"{TOOLS}/bfconvert", "-no-upgrade", "-overwrite", "-series", str(number), str(path), f"{folder}/{number}.tif"],
                           capture_output=True, check=True)
            with tifffile.TiffFile(f"{folder}/{number}.tif") as converted:
                entry["sha256"] = hashlib.sha256(b"".join(little(interleaved(page)) for page in converted.pages)).hexdigest()
    result[path.name] = series

(HERE / "expected.json").write_text(json.dumps(result, indent=1) + "\n")
