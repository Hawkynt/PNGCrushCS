"""Writes expected.json: what tifffile, and Bio-Formats where BFTOOLS names its bftools folder, read from each stack.

usage: python capture_oracle.py  (in this folder, with tifffile and numpy installed; tested with tifffile 2026.12.12,
numpy 2.x and bftools 9.0.0)
"""
import hashlib
import json
import os
import subprocess
import tempfile
from pathlib import Path

import numpy
import tifffile

HERE = Path(__file__).parent


def little(array):
    return numpy.ascontiguousarray(array.astype(array.dtype.newbyteorder("<"))).tobytes()


def numbers(value):
    return None if value is None else [float(v) for v in numpy.asarray(value, dtype=numpy.float64).ravel()]


def bioformats(path):
    tools = os.environ.get("BFTOOLS")
    if not tools:
        return None
    info = subprocess.run([f"{tools}/showinf", "-nopix", "-no-upgrade", str(path)], capture_output=True, text=True, check=True).stdout
    fields = dict(line.strip().split(" = ", 1) for line in info.splitlines() if " = " in line and line.startswith("\t"))
    with tempfile.TemporaryDirectory() as folder:
        # One TIFF page per plane, in Bio-Formats' own order of planes.
        subprocess.run([f"{tools}/bfconvert", "-no-upgrade", "-overwrite", str(path), f"{folder}/planes.tif"], capture_output=True, check=True)
        with tifffile.TiffFile(f"{folder}/planes.tif") as converted:
            data = b"".join(little(page.asarray()) for page in converted.pages)
    return {"imageCount": int(fields["Image count"]), "width": int(fields["Width"]), "height": int(fields["Height"]),
            "pixelType": fields["Pixel type"], "sha256": hashlib.sha256(data).hexdigest()}


result = {}
for path in sorted(HERE.glob("*.stk")):
    with tifffile.TiffFile(path) as tif:
        series = tif.series[0]
        array = series.asarray()
        meta = tif.stk_metadata
        result[path.name] = {
            "shape": list(array.shape), "dtype": str(array.dtype), "sha256": hashlib.sha256(little(array)).hexdigest(),
            "planes": meta["NumberPlanes"], "name": meta.get("Name", ""), "units": meta.get("CalibrationUnits", ""),
            "xCalibration": meta.get("XCalibration"), "yCalibration": meta.get("YCalibration"),
            "zDistance": numbers(meta.get("ZDistance")), "wavelengths": numbers(meta.get("Wavelengths")),
            "descriptions": meta.get("PlaneDescriptions", []), "stageLabels": meta.get("StageLabel"),
            "stagePositions": numbers(meta.get("StagePosition")), "absoluteZ": numbers(meta.get("AbsoluteZ")),
            "created": None if meta.get("DatetimeCreated") is None else [str(d) for d in meta["DatetimeCreated"]],
            "createTime": None if meta.get("CreateTime") is None else meta["CreateTime"].isoformat(),
            "imageProperty": None if meta.get("ImageProperty") is None else str(meta["ImageProperty"]["value"]),
            "bioFormats": bioformats(path),
        }

(HERE / "expected.json").write_text(json.dumps(result, indent=1) + "\n")
