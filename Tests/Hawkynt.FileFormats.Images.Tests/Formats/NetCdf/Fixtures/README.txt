byte_*, cf_*, trmm-*, geos_* and every other file not named below come unchanged from GDAL's test
suite (https://github.com/OSGeo/gdal, autotest/gdrivers/data/netcdf), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the reader. bad_cdf5_begin.nc is from the netCDF library's
(https://github.com/Unidata/netcdf-c, nc_test), BSD-3-Clause; see THIRD-PARTY-NOTICE.netCDF.txt.

cdf*.nc are written by the netCDF library 4.10.1 and gdal-*.nc by GDAL 3.12.2, both with
make_fixtures.py. written-*.nc are what this package's writer makes of NetCdfWrittenFiles.cs.

expected-values.tsv is what the netCDF library reads from all of them, and expected-rasters.tsv
what GDAL makes of their rasters, captured with capture_oracle.py. That GDAL reads no CDF-5, so
those files are in the first table only. Both tables also cover the files of the two test suites
that are not committed here: point NETCDF_SAMPLES at a folder with them to have them checked.
