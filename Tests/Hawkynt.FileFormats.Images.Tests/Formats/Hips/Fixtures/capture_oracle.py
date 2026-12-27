"""Prints what Netpbm's hipstopgm makes of HIPS files, for expected.tsv.

  python3 capture_oracle.py file.hips ... > expected.tsv

Columns: file, width, height (all frames stacked, as hipstopgm draws them), SHA-256 of the PGM's samples,
or "refused" where hipstopgm fails (it reads HIPS-1 bytes only).
"""
import hashlib
import os
import subprocess
import sys

for path in sys.argv[1:]:
    run = subprocess.run(["hipstopgm", path], capture_output=True)
    name = os.path.basename(path)
    if run.returncode != 0:
        print(f"{name}\t0\t0\trefused")
        continue
    pgm = run.stdout
    fields, at = [], 0
    while len(fields) < 4:
        while pgm[at:at + 1].isspace():
            at += 1
        end = at
        while not pgm[end:end + 1].isspace():
            end += 1
        fields.append(pgm[at:end])
        at = end
    assert fields[0] == b"P5" and fields[3] == b"255"
    print(f"{name}\t{int(fields[1])}\t{int(fields[2])}\t{hashlib.sha256(pgm[at + 1:]).hexdigest()}")
