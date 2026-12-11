"""Regenerates the DST fixtures beside this script with pyembroidery 1.5.1.

Usage: python3 generate.py

Every design is built here from code, written as DST by pyembroidery, then read back by
pyembroidery. What it read is saved as <name>.stitches.txt (one "x,y,COMMAND" line per entry,
then the header metadata and threads), and the design it read is written again as <name>.pes
where the design has no sequins, which the PES comparison needs.
"""
import os
import sys

import pyembroidery as p

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}

# Colours from the Brother chart, so a PES written from these maps every thread back exactly.
RED, BLUE, GREEN, YELLOW = "#ed171f", "#0a55a3", "#308777", "#ffff00"


def threaded(pattern, *colours):
    for i, colour in enumerate(colours):
        pattern.add_thread({"hex": colour, "description": "thread %d" % (i + 1), "catalog": "%04d" % (i + 1)})


def outline_and_fill():
    """Three threads: an outline, a zigzag fill, a far-away mark reached by a long jump; trims between."""
    pattern = p.EmbPattern()
    threaded(pattern, RED, BLUE, GREEN)
    pattern.metadata("name", "OUTLINE")
    pattern.metadata("author", "Test Suite")
    pattern.metadata("copyright", "none")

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
    pattern.stitch_abs(150, 120)  # one long stitch, split by the writer
    pattern.trim()
    pattern.color_change()

    pattern.move_abs(-300, 200)  # a jump long enough to need several records
    for i in range(12):
        pattern.stitch_abs(-300 + (i % 2) * 7, 200 + i * 5)
    pattern.move_abs(-280, 190)  # a short jump with no trim
    pattern.stitch_abs(-260, 190)
    pattern.end()
    return pattern


def plain():
    """No extended header: the reader has to choose colours on its own."""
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


def sequins():
    """Sequin mode on, sequins dropped along a line, sequin mode off, then ordinary stitches."""
    pattern = p.EmbPattern()
    threaded(pattern, YELLOW)
    pattern.metadata("name", "SEQUINS")
    pattern.stitch_abs(0, 0)
    pattern.stitch_abs(10, 0)
    pattern.add_stitch_relative(p.SEQUIN_MODE, 0, 0)
    for i in range(1, 9):
        pattern.add_stitch_absolute(p.SEQUIN_EJECT, 10 + i * 15, i * 2)
    pattern.add_stitch_relative(p.SEQUIN_MODE, 0, 0)
    for i in range(10):
        pattern.stitch_abs(130 - i * 13, 30 + (i % 2) * 8)
    pattern.end()
    return pattern


def dump(read, path):
    with open(path, "w", newline="\n") as out:
        for x, y, command in read.stitches:
            out.write("%d,%d,%s\n" % (x, y, NAMES[command & p.COMMAND_MASK]))
        for key in sorted(read.extras):
            out.write("META %s=%s\n" % (key, read.extras[key]))
        for thread in read.threadlist:
            out.write("THREAD %s,%s,%s\n" % (thread.hex_color(), thread.description, thread.catalog_number))


def main():
    designs = [("outline_fill", outline_and_fill(), {"version": "extended"}, True),
               ("plain", plain(), {}, True),
               ("sequins", sequins(), {"version": "extended"}, False)]
    for name, pattern, settings, as_pes in designs:
        dst = os.path.join(HERE, name + ".dst")
        p.write_dst(pattern, dst, settings)
        read = p.read_dst(dst)
        dump(read, os.path.join(HERE, name + ".stitches.txt"))
        if as_pes:
            p.write_pes(read, os.path.join(HERE, name + ".pes"))
        print(name, len(read.stitches), "entries")


if __name__ == "__main__":
    sys.exit(main())
