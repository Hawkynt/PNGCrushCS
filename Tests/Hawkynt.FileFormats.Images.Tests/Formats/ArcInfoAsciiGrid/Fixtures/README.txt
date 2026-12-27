byte.tif.grd, case_sensitive.*, float64.asc, nodata_*.asc, pixel_per_line* and
starting_with_nan.asc come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data/aaigrid), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the reader.

written-*.asc are what this package's writer makes of the grids in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every one of them, captured with
capture_oracle.py.
