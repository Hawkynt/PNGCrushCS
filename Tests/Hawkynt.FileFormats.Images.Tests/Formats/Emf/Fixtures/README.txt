Metafiles and what other programs draw from them.

Test*.emf come unaltered from the tests of LibreOffice (emfio/qa/cppunit/emf/data at commit
1302b679aeaf84f015b82da3e7d8508c79fd6615, https://github.com/LibreOffice/core), under the Mozilla
Public License 2.0, https://www.mozilla.org/MPL/2.0/.

All others are written by make_fixtures.py.

NAME.LibreOffice.png is what LibreOffice 26.8.3 draws from NAME.emf at the size its header states,
NAME.Wine.png what GDI+ and GDI of Wine 11.23 draw; both on white and with each block of pixels
averaged into one, so that no side has more than 160. Where the two programs differ, the picture is
from the one that knows the records in question.
