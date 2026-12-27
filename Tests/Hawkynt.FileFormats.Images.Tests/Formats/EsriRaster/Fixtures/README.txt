ehdr10.*, ehdr11.*, float32.*, int16_rat.* and wc_10m_CCCMA_A2a_2020_tmin_9.* come unchanged
from GDAL's test suite (https://github.com/OSGeo/gdal, autotest/gdrivers/data/ehdr), MIT
licence; see THIRD-PARTY-NOTICE.GDAL.txt beside the reader. The last is a real WorldClim header
with only two bytes of its data.

gdal-* are written by GDAL 3.12.2, or by capture_oracle.py for GDAL to read. written-* are what
this package's writer makes of the rasters in the tests. expected.tsv is what GDAL 3.12.2 reads
from all of them, captured with capture_oracle.py.

spec-* are laid out by make_fixtures.py as "Extendable Image Formats for ArcView GIS 3.1 and 3.2"
(Esri, July 1999) describes. GDAL reads none of them right: it takes a byte for every sample of
fewer than eight bits and leaves BANDROWBYTES, TOTALROWBYTES and BANDGAPBYTES unread.
spec-expected.tsv holds what went into them.
