"""Regenerates the expected stitch lists beside this script with pyembroidery 1.5.1.

Usage: python3 generate.py

Every <name>.u01 here is read by pyembroidery; what it read is saved as <name>.stitches.txt (one
"x,y,COMMAND" line per entry, ",needle" appended to a NEEDLE_SET) and written again as <name>.pes
for the PES comparison. The designs built from code below are first written as <name>.u01 by
pyembroidery's U01Writer.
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


def generated():
    """Three threads, trims, a long stitch the writer splits, a long jump, slow and fast stitches."""
    pattern = p.EmbPattern()
    for colour in ("#ed171f", "#0a55a3", "#308777"):
        pattern.add_thread({"hex": colour})
    for x in range(0, 121, 10):
        pattern.stitch_abs(x, (x // 10 % 2) * 15)
    pattern.trim()
    pattern.color_change()
    pattern.move_abs(-200, 300)
    pattern.add_stitch_relative(p.SLOW)
    pattern.stitch_abs(-190, 300)
    pattern.stitch_abs(150, 100)
    pattern.add_stitch_relative(p.FAST)
    pattern.stitch_abs(160, 110)
    pattern.trim()
    pattern.color_change()
    pattern.move_abs(40, -80)
    for i in range(8):
        pattern.stitch_abs(40 + i * 7, -80 + (i % 2) * 9)
    pattern.add_stitch_relative(p.STOP)
    pattern.stitch_abs(100, -60)
    pattern.end()
    return pattern


def main():
    p.write_u01(generated(), os.path.join(HERE, "generated.u01"))
    for path in sorted(glob.glob(os.path.join(HERE, "*.u01"))):
        name = os.path.splitext(path)[0]
        read = p.read(path)
        dump(read, name + ".stitches.txt")
        p.write_pes(read, name + ".pes")
        print(os.path.basename(path), len(read.stitches), "entries")


if __name__ == "__main__":
    sys.exit(main())
