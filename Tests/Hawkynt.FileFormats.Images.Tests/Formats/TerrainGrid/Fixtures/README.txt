crater-excerpt.bt is a part of 24 x 20 points of crater_0513.bt (http://vterrain.org/BT/),
made from elevation models of the U.S. Geological Survey, public domain.

NStopo-excerpt.dat has the first five columns of NStopo.dat of USGS Open-File Report
03-230 (https://pubs.usgs.gov/of/2003/ofr-03-230/DATA/), public domain.

rms-gaps.dat is tests/test_data/Surface_zmap.dat of resqpy
(https://github.com/bp/resqpy), MIT licence, Copyright (c) BP.

rms-surface.zmap and rms-commas.zmap are surfaces/etc/zmap_example.zmap and
zmap_example3.zmap of xtgeo-testdata (https://github.com/equinor/xtgeo-testdata),
LGPL-3.0, Equinor.

written-* are what this package's writers make of the grids in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every one of them, captured with
capture_terrain_oracle.py.
