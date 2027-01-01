gsg_ascii.grd, gsg_binary.grd and gsg_7binary.grd come unchanged from GDAL's test
suite (https://github.com/OSGeo/gdal, autotest/gdrivers/data/gsg), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the readers. They hold the same heights.

vendor-example.grd is the example grid on Golden Software's page on the text form.

written-* are what this package's writers make of the grids in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every one of them, captured with
capture_oracle.py.
