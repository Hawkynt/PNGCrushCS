hydroc1.gtx, test_ntv2_be.gsb and test_ntv2_le.gsb come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the readers.

nkgrf03vel_realigned_z_extract.gtx, test_nodata.gtx, test_hgrid_big_endian.gsb,
test_hgrid_little_endian.gsb and test_hgrid_ntv2_oversized_width.gsb (broken on purpose) come
unchanged from PROJ's (https://github.com/OSGeo/PROJ, data/tests), MIT licence, text below.

pvhpgn.gsb comes unchanged from https://github.com/OSGeo/proj-datumgrid (north-america). It is
NOAA's shift from NAD83 to NAD83 (HARN) for Puerto Rico and the Virgin Islands, public domain.

wyhpgn.los, test.b and test_little_endian.b come unchanged from GDAL's test suite, too
(loslas and noaa_b). The last two leave the lengths around their records 0.

pvhpgn.los and pvhpgn.las are the same shift in the files of NADCON 2.1
(https://geodesy.noaa.gov/PC_PROD/NADCON/), nadcon5.*.b comes from the final builds of
NADCON 5.0 (https://geodesy.noaa.gov/pub/nadcon5/20160901release/Builds/) and guvd63.*.b
from those of VERTCON 3.0 (https://geodesy.noaa.gov/pub/vertcon3/20190601release/Builds/),
all unchanged. vertcone-excerpt.94 and haw93-excerpt.geo are 30 columns and 20 rows cut out of
VERTCON 2's vertcone.94 (https://geodesy.noaa.gov/PC_PROD/VERTCON/) and GEOID93's HAW93.GEO
(https://geodesy.noaa.gov/pub/GEOID/GEOID93/PC/), with the place moved to fit. All are works of
NOAA's National Geodetic Survey and in the public domain.

cgg2013ai08_reduced.byn, test_invalid_header_bytes.byn and test.isg come unchanged from GDAL's
test suite (byn and isg).

Madeira_2015_GEOMAD_gravG_20210203.isg and Ghana_2017_GGG2017_gravG_20220616.isg come unchanged
from the International Service for the Geoid (https://www.isgeoid.polimi.it/Geoid/reg_list.html).
macas-excerpt.isg is 10 columns and 8 rows cut out of its
Macas_City_2021_GEOID-MACAS2021_geomG_20220519.isg, with the place moved to fit. All three are under
the Creative Commons Attribution 4.0 licence (https://creativecommons.org/licenses/by/4.0/); each
file names its authors at the top.

written-* are what this package's writers make of the grids in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every .gsb and .gtx file, captured with
capture_oracle.py, and expected-noaa.tsv what it decodes from the .los, .las, .geo, .94 and .b
files, captured with capture_noaa_oracle.py. expected-geoid.tsv is what it decodes from the .byn,
.err and .isg files, captured with capture_geoid_oracle.py; it does not read grids in metres such as
macas-excerpt.isg.

PROJ:

  All source, data files and other contents of the PROJ package are
  available under the following terms.  Note that the PROJ 4.3 and earlier
  was "public domain" as is common with US government work, but apparently
  this is not a well defined legal term in many countries. Frank Warmerdam placed
  everything under the following MIT style license because he believed it is
  effectively the same as public domain, allowing anyone to use the code as
  they wish, including making proprietary derivatives.

  Initial PROJ 4.3 public domain code was put as Frank Warmerdam as copyright
  holder, but he didn't mean to imply he did the work. Essentially all work was
  done by Gerald Evenden.

  Copyright information can be found in source files.

   --------------

   Permission is hereby granted, free of charge, to any person obtaining a
   copy of this software and associated documentation files (the "Software"),
   to deal in the Software without restriction, including without limitation
   the rights to use, copy, modify, merge, publish, distribute, sublicense,
   and/or sell copies of the Software, and to permit persons to whom the
   Software is furnished to do so, subject to the following conditions:

   The above copyright notice and this permission notice shall be included
   in all copies or substantial portions of the Software.

   THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS
   OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
   FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
   THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
   LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
   FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
   DEALINGS IN THE SOFTWARE.
