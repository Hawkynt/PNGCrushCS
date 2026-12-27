"""Regenerates the expected SEW stitch lists beside this script with pyembroidery 1.5.1.

Usage: python3 generate.py

Every <name>.sew here is read by pyembroidery; what it read is saved as <name>.stitches.txt (one
"x,y,COMMAND" line per entry, ",needle" appended to a NEEDLE_SET) and written again as <name>.pes
for the PES comparison. pyembroidery has no SEW writer, so every fixture is a real file.
"""
import glob
import os
import sys

import pyembroidery as p
from pyembroidery.EmbFunctions import decode_embroidery_command

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.NEEDLE_SET: "NEEDLE_SET", p.SEQUIN_MODE: "SEQUIN_MODE",
         p.SEQUIN_EJECT: "SEQUIN_EJECT", p.SLOW: "SLOW", p.FAST: "FAST"}


def dump(read, path):
    with open(path, "w", newline="\n") as out:
        for x, y, command in read.stitches:
            name = NAMES[command & p.COMMAND_MASK]
            if command & p.COMMAND_MASK == p.NEEDLE_SET:
                out.write("%d,%d,%s,%d\n" % (x, y, name, decode_embroidery_command(command)[2]))
            else:
                out.write("%d,%d,%s\n" % (x, y, name))
        for thread in read.threadlist:
            out.write("THREAD %s,%s,%s\n" % (thread.hex_color(), thread.description, thread.catalog_number))


def main():
    for path in sorted(glob.glob(os.path.join(HERE, "*.sew"))):
        name = os.path.splitext(path)[0]
        read = p.read(path)
        dump(read, name + ".stitches.txt")
        p.write_pes(read, name + ".pes")
        print(os.path.basename(path), len(read.stitches), "entries")


if __name__ == "__main__":
    sys.exit(main())
