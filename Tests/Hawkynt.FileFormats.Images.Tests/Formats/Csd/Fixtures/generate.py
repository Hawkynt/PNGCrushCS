"""Captures libembroidery's reading of the CSD samples beside this script.

Usage: LIBEMBROIDERY_SEW=/path/to/sew python3 generate.py

pyembroidery has no CSD reader. libembroidery (https://github.com/Embroidermodder/libembroidery,
zlib licence), whose format-csd.c the reader here is converted from, is built (make) and its `sew`
tool converts each sample to its CSV form. That CSV is turned into <sample>.stitches.txt in the
line form the other embroidery fixtures use: "x,y,COMMAND", tenths of a millimetre, Y pointing
down. libembroidery's own opening JUMP to 0,0 is dropped, its TRIM (a move without sewing) is
written JUMP and its COLOR is written COLOR_CHANGE.

The samples come from https://github.com/EmbroidePy/samples (MIT).
"""
import csv
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
SAMPLES = "https://raw.githubusercontent.com/EmbroidePy/samples/master/"
FILES = ["random1-wilcom.CSD", "scene-wilcom.CSD", "spiralbox-wilcom-b.CSD"]
NAMES = {"STITCH": "STITCH", "TRIM": "JUMP", "JUMP": "JUMP", "COLOR": "COLOR_CHANGE", "END": "END"}


def main():
    sew = os.environ["LIBEMBROIDERY_SEW"]
    for name in FILES:
        path = os.path.join(HERE, name)
        if not os.path.exists(path):
            import urllib.request
            urllib.request.urlretrieve(SAMPLES + name, path)
        with tempfile.TemporaryDirectory() as scratch:
            out = os.path.join(scratch, "out.csv")
            subprocess.run([sew, path, out], check=True, stdout=subprocess.DEVNULL)
            with open(out, newline="") as handle:
                rows = [row for row in csv.reader(handle) if row and row[0] == "*"]
        if rows and rows[0][1] == "JUMP" and float(rows[0][2]) == 0 and float(rows[0][3]) == 0:
            rows = rows[1:]
        with open(path + ".stitches.txt", "w", newline="\n") as dump:
            for _, kind, x, y in rows:
                dump.write("%d,%d,%s\n" % (round(float(x) * 10), -round(float(y) * 10), NAMES[kind]))
        print(name, len(rows), "entries")


if __name__ == "__main__":
    sys.exit(main())
