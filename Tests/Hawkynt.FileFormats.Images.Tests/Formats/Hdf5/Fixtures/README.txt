*.nc, deflate.h5, dummy_HDFEOS_*, float32_big_endian.h5, u8be.h5, complex.h5 and
FillValue_of_different_type.h5 come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data/hdf5 and .../netcdf), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the reader. ex_image2.h5 (hl/tools/gif2h5/testfiles, release 1.12.2)
and h5stat_tsohm.h5 (tools/test/testfiles) are from the HDF5 library
(https://github.com/HDFGroup/hdf5), BSD-3-Clause; see THIRD-PARTY-NOTICE.HDF5.txt.

made-*.h5 are written by libhdf5 through h5py with make_fixtures.py: every index of chunks, every
filter, and types and groups in the old and the new form. written-*.h5 are what this package's writer
makes of Hdf5WrittenFiles.cs.

expected-values.tsv is what libhdf5 reads of every object and attribute of all of them, and
expected-rasters.tsv what GDAL 3.12.2 makes of their rasters, captured with capture_oracle.py. Rows for
more files can be added with their paths behind the folder; the tests look for such files in the folder
HDF5_SAMPLES names.
