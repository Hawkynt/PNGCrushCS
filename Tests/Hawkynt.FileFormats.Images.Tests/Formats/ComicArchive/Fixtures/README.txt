science.*, mac.cbz, empty.cbz   test files of comicbox (https://github.com/ajslater/comicbox, LGPL-3.0);
                                the pages are from Captain Science 1 (1950), which is in the public domain
made-*                          archives of every packing, made here by make_comic_fixtures.py with 7-Zip and bsdtar
rar*.cbr, ace-*.cba             codec vectors of CompressionWorkbench (LGPL-3.0) and libarchive (BSD-2-Clause, the two
                                rar*-encrypted), their files renamed to count as pages; the contents are no pictures
expected.tsv                    what 7-Zip 26, bsdtar and acefile unpack: file, name, length, MD5

Make all of it again: python3 -I make_comic_fixtures.py <folder of codec vectors> .
