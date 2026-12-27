n43.dt0, n43_partial_cols.dt0, n43_sparse_cols.dt0, n43_coord_inverted.dt0 and
w118n033_trunc.dt1 come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the reader. The last two are header only.

gdal-s73w069.dt0 was written by GDAL 3.12.2, and twos-complement.dt0 and
falconview.dt0 were derived from it, all with make_variants.py.

written-*.dt0 are what this package's writer makes of the cells in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every one of them with its checksum
verification on, captured with capture_oracle.py.

The written cells taller than one post have an odd number of them, as every real one
does: GDAL 3.12.2 returns the two middle rows of a cell with an even number swapped.
