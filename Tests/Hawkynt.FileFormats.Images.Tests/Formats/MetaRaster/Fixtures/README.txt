gdal-* are frmts/mrf samples of GDAL (https://github.com/OSGeo/gdal, autotest/gdrivers/data/mrf),
MIT licence. gdal-lerc-v1 has tiles of the first version of LERC.

modis-quality is MCD43A4.A2019111.h30v06.006.2019120033434_01.mrf of
https://github.com/aliyun/alibabacloud-analyticdb-spark (ganos/src/main/resources),
Apache-2.0, made from MODIS data of NASA.

onearth-paletted is test_reproject_paletted.mrf of https://github.com/nasa-gibs/onearth
(src/test/mod_wmts_wrapper_test_data), Apache-2.0.

made-* were written by GDAL 3.12.2 for these tests; made-jpeg12 has one tile of 12 bits
made by libjpeg-turbo, and made-jpeg12.expected is what that library reads from it.

qb3/* were written by libQB3 2.1.2 (https://github.com/lucianpls/QB3) for these tests.
The names state type, mode, columns, rows, bands and bytes a sample, and expected.tsv has
the SHA-256 of what that library reads from each.

written-* are what this package's writer makes of the rasters in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every raster, captured with
capture_meta_raster_oracle.py.
