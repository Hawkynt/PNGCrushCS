No HIPS file with a licence that allows committing it was found (QuIP's tst.hips1 is under
NOSA 1.3). make_fixtures.py lays the sequences out by hand and writes spec-expected.tsv, what
each holds by construction; written-*.hips are what HipsTests.cs writes (UPDATE_HIPS_WRITTEN
names a folder to write them to anew).

expected.tsv is what hipstopgm of Netpbm 10.86.51 made of all of them, captured with
capture_oracle.py; "refused" where it fails (it reads HIPS-1 bytes, one field a line, only).
