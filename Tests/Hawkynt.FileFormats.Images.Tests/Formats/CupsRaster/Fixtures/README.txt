gs-* are written by Ghostscript 10.08.1, by its devices cups and pwgraster (capture_oracle.sh --gs).

every-kind.cups is laid out by make_fixtures.py, not by a RIP: a page of random samples for every colour
space, depth and colour order, under gzip. libcups-packed.cups is what libcups 2.4.21 writes of its pages in
version 2, and libcups-pwg.pwg what it writes in PWG mode of those PWG 5102.4 knows. libcups 2.4.21 refuses
19 of the pages, those with three colours below 8 bits or six of 1 bit in chunks, which the specification
and libcups' successor or rasterview do know; where it reads a page it reads the same samples as the table says.

onepage-letter-300-black-1.pwg comes unchanged from libcups (https://github.com/OpenPrinting/libcups,
examples), Apache License 2.0; see THIRD-PARTY-NOTICE.CUPS.txt beside the reader.

expected.tsv and every-kind.rgb.gz are what rasterview's copy of the CUPS stream code reads from all of
them and what its RasterDisplay.cxx shows; capture_oracle.sh captures them.

expected-pwg-samples.tsv is the same for the samples of the Printer Working Group,
https://ftp.pwg.org/pub/pwg/ipp/examples/pwg-raster-samples-150dpi-20180607.zip, and the two examples of
libcups. The PWG's files may not be passed on: PWG_SAMPLES names the folder they were unpacked to.
