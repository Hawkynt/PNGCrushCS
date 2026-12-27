"""Regenerates the embroidery fixtures beside this script with pyembroidery 1.5.1.

Usage: python3 generate.py

Every design is built here from code and written by pyembroidery as PEC, EXP, JEF and VP3. Each
file is read back by pyembroidery; what it read is saved as <name>.<ext>.txt in the notation of
EmbroideryOracle.DumpScript (stitch lines, then THREAD lines), and the design it read is written
again, without re-encoding, as <name>.<ext>.pes for the comparison with this package's PES drawing.
"""
import os
import random
import subprocess
import sys

import pyembroidery as p

HERE = os.path.dirname(os.path.abspath(__file__))
DUMP = os.path.join(HERE, "dump.py")

# Colours from the Brother chart, so that PEC and PES name every thread exactly.
RED, BLUE, TEAL, YELLOW = "#ed171f", "#0a55a3", "#008777", "#ffff00"


def threaded(pattern, *colours):
    for i, colour in enumerate(colours):
        pattern.add_thread({"hex": colour, "description": "thread %d" % (i + 1), "catalog": "%04d" % (i + 1),
                            "brand": "Test"})


def outline_and_fill():
    """Three threads: an outline, a zigzag fill with one long stitch, a far mark reached by a long jump."""
    pattern = p.EmbPattern()
    threaded(pattern, RED, BLUE, TEAL)
    pattern.metadata("name", "OUTLINE")
    pattern.move_abs(-60, -40)
    for x in range(-60, 61, 10):
        pattern.stitch_abs(x, -40)
    for y in range(-40, 41, 10):
        pattern.stitch_abs(60, y)
    for x in range(60, -61, -10):
        pattern.stitch_abs(x, 40)
    for y in range(40, -41, -10):
        pattern.stitch_abs(-60, y)
    pattern.trim()
    pattern.color_change()
    pattern.move_abs(-50, -30)
    for i, x in enumerate(range(-50, 51, 4)):
        pattern.stitch_abs(x, -30 if i % 2 == 0 else 30)
    pattern.stitch_abs(150, 120)  # one long stitch, split by every writer
    pattern.trim()
    pattern.color_change()
    pattern.move_abs(-300, 200)  # a jump long enough to need several records in EXP and JEF
    for i in range(12):
        pattern.stitch_abs(-300 + (i % 2) * 7, 200 + i * 5)
    pattern.move_abs(-280, 190)  # a short jump with no trim
    pattern.stitch_abs(-260, 190)
    pattern.end()
    return pattern


def plain():
    """No threads: the readers choose colours on their own."""
    pattern = p.EmbPattern()
    pattern.metadata("name", "PLAIN")
    for i in range(20):
        pattern.stitch_abs(i * 6, (i % 3) * 9)
    pattern.color_change()
    pattern.move_abs(0, 40)
    for i in range(20):
        pattern.stitch_abs(i * 6, 40 + (i % 2) * 11)
    pattern.end()
    return pattern


def stops():
    """The same thread on both sides of a stop, then a colour change to a second thread."""
    pattern = p.EmbPattern()
    threaded(pattern, YELLOW, BLUE)
    pattern.metadata("name", "STOPS")
    for i in range(10):
        pattern.stitch_abs(i * 8, (i % 2) * 6)
    pattern.stop()
    for i in range(10):
        pattern.stitch_abs(80 - i * 8, 20 + (i % 2) * 6)
    pattern.trim()
    pattern.color_change()
    pattern.move_abs(0, 50)
    for i in range(10):
        pattern.stitch_abs(i * 9, 50 + (i % 2) * 7)
    pattern.end()
    return pattern


def main():
    random.seed(1088)  # fix_color_count fills missing threads with random ones
    designs = [("outline_fill", outline_and_fill()), ("plain", plain()), ("stops", stops())]
    settings = {"jef": {"date": "20261227120000"}}
    for name, pattern in designs:
        for ext in ("pec", "exp", "jef", "vp3"):
            path = os.path.join(HERE, "%s.%s" % (name, ext))
            pattern.write(path, **settings.get(ext, {}))
            dump = subprocess.run([sys.executable, DUMP, path], check=True, capture_output=True, text=True).stdout
            with open(path + ".txt", "w", newline="\n") as out:
                out.write(dump)
            read = p.read(path)
            p.write_pes(read, path + ".pes", {"encode": False})  # as read, not re-encoded
            print(path, len(read.stitches), "entries")


if __name__ == "__main__":
    sys.exit(main())
