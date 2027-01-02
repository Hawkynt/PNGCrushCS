gdal-byte.mbtiles, gdal-byte-jpeg.mbtiles and gdal-world-webp.mbtiles are
autotest/gdrivers/data/mbtiles/byte.mbtiles, byte_jpeg.mbtiles and world_l1_webp.mbtiles
of GDAL (https://github.com/OSGeo/gdal), MIT licence.

made-*.gpkg are written by GDAL 3.12.2 and made-view.mbtiles by SQLite, both with
capture_tile_set_oracle.py --make; the view repeats the tile of gdal-byte.mbtiles.

written-* are what this package's writers make of the pictures in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every level of them, captured with
capture_tile_set_oracle.py.
