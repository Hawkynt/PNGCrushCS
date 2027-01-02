"""What GDAL's MBTiles and GPKG drivers decode from tile sets, and tile sets that GDAL and SQLite write.

usage: capture_tile_set_oracle.py <directory> > expected.tsv        (needs rasterio, which brings GDAL)
       capture_tile_set_oracle.py --make <directory>                writes made-*.gpkg and made-view.mbtiles

Columns: file, table, level, columns, rows, SHA-256 of the picture GDAL shows within the stated bounds: RGBA with zeros where
it is transparent, or for a coverage its values as little-endian doubles with not-a-number where there are none. GDAL rounds
the values of coverages of whole numbers. For JPEG and WebP, which every decoder rounds in its own way, ~ and the mean of each
channel instead.
"""
import contextlib
import hashlib
import os
import pathlib
import sqlite3
import sys
import warnings

import numpy
import rasterio
from rasterio.enums import Resampling
from rasterio.transform import from_origin

os.environ["GDAL_PAM_ENABLED"] = "NO"
os.environ["OGR_CURRENT_DATE"] = "2000-01-01T00:00:00.000Z"
warnings.filterwarnings("ignore")


def make(directory):
    y, x = numpy.mgrid[0:90, 0:150]
    place = from_origin(500000, 5000000, 20, 20)
    colours = numpy.stack([x, y * 2, (x * y) % 256, numpy.where((x - 75) ** 2 + (y - 45) ** 2 < 2500, 255, 0)]).astype("uint8")
    heights = (x * 7 - y * 11).astype("int16")
    heights[10:20, 30:60] = -32768
    depths = numpy.sin(x / 9) * y * 12.5
    depths[50:, :20] = -9999
    for name, cells, options in (
        ("made-colours", colours, {"TILE_FORMAT": "PNG"}),
        ("made-int16", heights[None], {"nodata": -32768}),
        ("made-float", depths.astype("float32")[None], {"nodata": -9999}),
    ):
        path = directory / f"{name}.gpkg"
        path.unlink(missing_ok=True)
        with rasterio.open(path, "w", driver="GPKG", width=150, height=90, count=len(cells), dtype=cells.dtype, crs="EPSG:32633", transform=place,
                           BLOCKSIZE=64, RASTER_TABLE="tiles", **options) as grid:
            grid.write(cells)
        with rasterio.open(path, "r+") as grid:
            grid.build_overviews([2], Resampling.nearest)

    # Every tile once, as most tools for MBTiles keep them: a view finds the picture of each place.
    path = directory / "made-view.mbtiles"
    path.unlink(missing_ok=True)
    with contextlib.closing(sqlite3.connect(directory / "gdal-byte.mbtiles")) as source:
        tile = source.execute("SELECT tile_data FROM tiles").fetchone()[0]
    with contextlib.closing(sqlite3.connect(path)) as base:
        base.executescript("""
            CREATE TABLE map (zoom_level INTEGER, tile_column INTEGER, tile_row INTEGER, tile_id TEXT, PRIMARY KEY (tile_row, zoom_level, tile_column)) WITHOUT ROWID;
            CREATE TABLE images (tile_data BLOB, tile_id TEXT PRIMARY KEY);
            CREATE TABLE metadata (name TEXT, value TEXT);
            CREATE VIEW tiles AS SELECT map.zoom_level AS zoom_level, map.tile_column AS tile_column, map.tile_row AS tile_row, images.tile_data AS tile_data
              FROM map JOIN images ON images.tile_id = map.tile_id;
        """)
        base.execute("INSERT INTO images VALUES (?, 'grey')", (tile,))
        base.executemany("INSERT INTO map VALUES (2, ?, ?, 'grey')", [(0, 0), (1, 1), (1, 2), (3, 3)])
        base.executemany("INSERT INTO metadata VALUES (?, ?)", [("name", "view"), ("format", "png")])
        base.commit()


def levels(path):
    """Every table and level that has tiles."""
    with contextlib.closing(sqlite3.connect(f"file:{path}?mode=ro", uri=True)) as base:
        if path.suffix == ".mbtiles":
            tables = [(None, False, "tiles")]
        else:
            tables = [(n, t != "tiles", n) for n, t in base.execute("SELECT table_name, data_type FROM gpkg_contents WHERE data_type IN ('tiles', '2d-gridded-coverage')")]
        for name, is_coverage, table in tables:
            quoted = table.replace('"', '""')
            for (level,) in base.execute(f'SELECT DISTINCT zoom_level FROM "{quoted}" ORDER BY zoom_level DESC').fetchall():
                yield name, is_coverage, level


if __name__ == "__main__":
    if sys.argv[1] == "--make":
        make(pathlib.Path(sys.argv[2]))
        sys.exit()
    for path in sorted(p for p in pathlib.Path(sys.argv[1]).iterdir() if p.suffix in (".mbtiles", ".gpkg")):
        for table, is_coverage, level in levels(path):
            options = {} if is_coverage else {"BAND_COUNT": "4"}
            with rasterio.open(f"GPKG:{path}:{table}" if table else path, ZOOM_LEVEL=level, **options) as grid:
                cells = grid.read()
                if is_coverage:
                    values = cells[0].astype("<f8")
                    if grid.nodata is not None:
                        values[cells[0] == numpy.array(grid.nodata).astype(cells.dtype)] = numpy.nan
                    data = values + 0.0
                else:
                    data = numpy.moveaxis(cells, 0, 2).copy()
                    data[data[..., 3] == 0] = 0
                is_lossy = path.stem.startswith("gdal-") and path.stem.endswith(("jpeg", "webp"))
                print(path.name, table or "", level, grid.width, grid.height, "~" + ",".join(f"{v:.3f}" for v in data.mean(axis=(0, 1))) if is_lossy else hashlib.sha256(numpy.ascontiguousarray(data).tobytes()).hexdigest(), sep="\t")
