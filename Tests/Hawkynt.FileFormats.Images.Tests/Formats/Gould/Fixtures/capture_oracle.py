"""Prints what Netpbm's gouldtoppm makes of Gould files, for expected.tsv.

  python3 capture_oracle.py file.gould ... > expected.tsv

Columns: file, width, height, SHA-256 of the PPM's samples (red, green, blue), or "refused" where gouldtoppm fails.
"""
import hashlib
import os
import subprocess
import sys

for path in sys.argv[1:]:
    run = subprocess.run(["gouldtoppm", path], capture_output=True)
    name = os.path.basename(path)
    if run.returncode != 0:
        print(f"{name}\t0\t0\trefused")
        continue
    ppm = run.stdout
    fields, at = [], 0
    while len(fields) < 4:
        while ppm[at:at + 1].isspace():
            at += 1
        end = at
        while not ppm[end:end + 1].isspace():
            end += 1
        fields.append(ppm[at:end])
        at = end
    assert fields[0] == b"P6" and fields[3] == b"255"
    print(f"{name}\t{int(fields[1])}\t{int(fields[2])}\t{hashlib.sha256(ppm[at + 1:]).hexdigest()}")
