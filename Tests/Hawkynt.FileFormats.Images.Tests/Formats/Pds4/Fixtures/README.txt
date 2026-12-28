byte_pds4_*, missing_constant_*, oblique_cylindrical* and M044416018* come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data/pds4), MIT licence; see THIRD-PARTY-NOTICE.GDAL.txt beside the
reader. missing_constant_* state more elements than their data file has, and are read with other data in the tests.
M044416018S_map_raw.tif states 82056 rows of 26454 numbers and has none of them.

test_* come unchanged from the tests of pds4_tools (https://github.com/Small-Bodies-Node/pds4_tools,
pds4_tools/tests/data), BSD licence; see THIRD-PARTY-NOTICE.pds4_tools.txt beside the reader.

gdal-* are written by GDAL 3.12.2, and made-* by capture_oracle.py for GDAL and pds4_tools to read. written-* are what
this package's writer makes of the pictures and numbers in the tests. expected.tsv is what GDAL 3.12.2 reads from all of
them and expected-pds4_tools.tsv what pds4_tools 1.4 reads, both captured with capture_oracle.py.
