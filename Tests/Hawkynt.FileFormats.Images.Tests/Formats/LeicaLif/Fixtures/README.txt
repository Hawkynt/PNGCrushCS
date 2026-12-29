Leica files made by make_fixtures.py, without any code of this package, and expected.tsv, what liffile reads of them
(capture_oracle.py).

version1.lif     version 1 with 32-bit block sizes; two channels of 12 bits; a recording that was stopped at once
mosaic.lif       four tiles at two times in three channels, with their places and times
kinds.lif        colour in padded rows, two channels of colour, floats of 16 and 32 bits, 32-bit numbers
old.lof          a LOF of LAS AF, whose XML is bare <Data>
project/         Whole.xlef: images as TIFF, PNG, BMP and LOF; Inner Folder.xlcf: UTF-16, pages of one TIFF;
                 Jpeg.xlef and Deep Jpeg.xlef: grey JPEG stored in colour; Rest.xlef: names a file that is not there

Bio-Formats 9.0.0 (bfconvert) reads the same planes of version1.lif, mosaic.lif, old.lof, Whole.xlef and Jpeg.xlef.
In kinds.lif it agrees on "two colours" and "single", takes the 16-bit floats for whole numbers and the 32-bit numbers
for floats, and does not find the padded rows. It opens no .xlcf, needs every file to be there, and fails with
Deep Jpeg.xlef; liffile leaves that one out too.
