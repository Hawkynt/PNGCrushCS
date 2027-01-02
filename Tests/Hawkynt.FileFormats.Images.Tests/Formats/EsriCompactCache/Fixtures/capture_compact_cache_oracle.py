"""What GDAL's ESRIC driver decodes from Esri compact caches.

usage: capture_compact_cache_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)

Columns: file, level, left and top edge in the grid of the level, width, height, SHA-256 of the RGBA samples with zeros where
it is transparent. GDAL has no opacity for caches of JPEG tiles, which stands as opaque here. Levels it fails at are left out.
GDAL reads storage version 2 only, so the tiles of a version 1 cache are first put into a bundle of version 2.
"""
import hashlib
import os
import pathlib
import struct
import sys
import tempfile
import warnings

import numpy
import rasterio
from rasterio.windows import Window

os.environ["GDAL_PAM_ENABLED"] = "NO"
warnings.filterwarnings("ignore")
SIDE = 128


def second_version(bundle, index):
    """The tiles of a version 1 bundle, whose index goes down the columns, in one of version 2, whose index goes along the rows."""
    entries, parts, at = [0] * SIDE**2, [], 64 + 8 * SIDE**2
    for column in range(SIDE):
        for row in range(SIDE):
            place = 16 + 5 * (column * SIDE + row)
            offset = int.from_bytes(index[place:place + 5], "little")
            (size,) = struct.unpack_from("<I", bundle, offset)
            if size:
                entries[row * SIDE + column] = size << 40 | at + 4
                parts.append(bundle[offset:offset + 4 + size])
                at += 4 + size
    header = struct.pack("<16I", 3, SIDE**2, 0, 5, 0, 0, at, 0, 40, 0, 20 + 8 * SIDE**2, 3, 16, SIDE**2, 5, 8 * SIDE**2)
    return header + struct.pack(f"<{SIDE**2}Q", *entries) + b"".join(parts)


def show(name, path, levels, **options):
    """Every level of a cache; the finest is the picture, the others are its overviews."""
    for number, level in enumerate(levels):
        if number:
            options["OVERVIEW_LEVEL"] = str(number - 1)
        with rasterio.open(path, EXTENT_SOURCE="TILING_SCHEME", **options) as grid:
            # The whole grid of a level is mostly empty, and the part with tiles is what matters.
            try:
                cells = grid.read(window=Window(0, 0, min(grid.width, 2048), min(grid.height, 2048)))
            except rasterio.errors.RasterioIOError:
                continue
        if len(cells) == 3:
            cells = numpy.concatenate([cells, numpy.full_like(cells[:1], 255)])
        pixels = numpy.moveaxis(cells, 0, 2).copy()
        pixels[pixels[..., 3] == 0] = 0
        print(name, level, 0, 0, pixels.shape[1], pixels.shape[0], hashlib.sha256(pixels.tobytes()).hexdigest(), sep="\t")


if __name__ == "__main__":
    folder = pathlib.Path(sys.argv[1])
    show("esri-usa.tpkx", folder / "esri-usa.tpkx", (2, 1, 0))
    show("written-rgb.tpkx", folder / "written-rgb.tpkx", (1,))
    show("written-placed.tpkx", folder / "written-placed.tpkx", (3,))
    with tempfile.TemporaryDirectory() as temporary:
        cache = pathlib.Path(temporary)
        (cache / "_alllayers" / "L00").mkdir(parents=True)
        conf = (folder / "osgearth-conf.xml").read_text(encoding="utf-8-sig")
        # Only level 0 is here, and only its grid is wanted.
        conf = conf[:conf.index("</LODInfo>") + 10] + conf[conf.index("</LODInfos>"):]
        (cache / "conf.xml").write_text(conf.replace("StorageModeCompact<", "StorageModeCompactV2<"))
        (cache / "_alllayers" / "L00" / "R0000C0000.bundle").write_bytes(second_version((folder / "osgearth-L00.bundle").read_bytes(), (folder / "osgearth-L00.bundlx").read_bytes()))
        show("osgearth-L00.bundle", cache / "conf.xml", (0,))
