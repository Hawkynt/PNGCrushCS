N43W080.SRTMGL1.hgt.zip and S01E006.hgt.gz hold tiles GDAL 3.12.2's SRTMHGT driver
wrote from n43.dt0 of GDAL's test suite (https://github.com/OSGeo/gdal,
autotest/gdrivers/data), MIT licence; see THIRD-PARTY-NOTICE.GDAL.txt beside the
reader. N43W080.SRTMSWBD.raw.zip is a made-up mask. make_fixtures.py makes all three.

expected.tsv is what GDAL 3.12.2 decodes from them, from the tiles SrtmHgtTests.cs
writes and from whole tiles that are not committed, captured with capture_oracle.py:

  N00E006.hgt.gz, N43W080.hgt.gz, S34E018.hgt.gz
    https://s3.amazonaws.com/elevation-tiles-prod/skadi/<N00>/<N00E006>.hgt.gz
  N44E007.hgt, N47E008.hgt
    https://viewfinderpanoramas.org/dem3/L32.zip

Point SRTM_CORPUS at a folder with those five to run them.
To capture anew after a change to the writer, point UPDATE_SRTM_TILES at an empty
folder, run TheWriter_StillWritesWhatGdalRead, and give the script all folders.
