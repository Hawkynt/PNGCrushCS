hydroc1.gtx, test_ntv2_be.gsb and test_ntv2_le.gsb come unchanged from GDAL's test suite
(https://github.com/OSGeo/gdal, autotest/gdrivers/data), MIT licence; see
THIRD-PARTY-NOTICE.GDAL.txt beside the readers.

nkgrf03vel_realigned_z_extract.gtx, test_nodata.gtx, test_hgrid_big_endian.gsb,
test_hgrid_little_endian.gsb and test_hgrid_ntv2_oversized_width.gsb (broken on purpose) come
unchanged from PROJ's (https://github.com/OSGeo/PROJ, data/tests), MIT licence, text below.

pvhpgn.gsb comes unchanged from https://github.com/OSGeo/proj-datumgrid (north-america). It is
NOAA's shift from NAD83 to NAD83 (HARN) for Puerto Rico and the Virgin Islands, public domain.

written-* are what this package's writers make of the grids in the tests.

expected.tsv is what GDAL 3.12.2 decodes from every one of them, captured with
capture_oracle.py.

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
