No Gould file exists anywhere public and no program writes one. make_fixtures.py lays the files
out by hand from what Netpbm's gouldtoppm.c reads; written-*.gould are what GouldTests.cs writes
(UPDATE_GOULD_WRITTEN names a folder to write them to anew).

expected.tsv is what gouldtoppm of Netpbm 10.86.51 made of all of them, captured with
capture_oracle.py; "refused" where it fails (four-bits.gould: colour type 0).
