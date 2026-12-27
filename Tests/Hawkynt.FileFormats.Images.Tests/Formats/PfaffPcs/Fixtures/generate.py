"""Captures pyembroidery 1.5.1's reading of the sample files beside this script.

Usage: python3 generate.py

Each <sample> listed below (from https://github.com/EmbroidePy/samples, MIT) is read with
pyembroidery and what it read is saved as <sample>.stitches.txt: one "x,y,COMMAND" line per stitch
list entry (Y pointing down; whole numbers as integers, anything else with three decimals), then
one "THREAD #rrggbb,description,catalog" line per thread. The tests hold this package's readers to
these files line for line, so the comparison runs on machines without pyembroidery.
"""
import os
import sys

import pyembroidery as p

HERE = os.path.dirname(os.path.abspath(__file__))
SAMPLES = "https://raw.githubusercontent.com/EmbroidePy/samples/master/"
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.NEEDLE_SET: "NEEDLE_SET",
         p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}

FILES = [
    "random1-wilcom.PCS",
    "random1-me.pcs",
    "random1-premier.pcs",
    "spiralbox-wilcom-b.PCD",
    "spiralbox-wilcom-a.PCQ",
    "random1-me.pcm",
    "scene-wilcom.PCM",
]


def number(value):
    return "%d" % value if value == int(value) else "%.3f" % value


def command(value):
    name = NAMES[value & p.COMMAND_MASK]
    if value & p.COMMAND_MASK == p.NEEDLE_SET:
        name += ":%d" % (((value >> 16) & 0xFF) - 1)
    return name


def dump(pattern, path):
    with open(path, "w", newline="\n") as out:
        for x, y, c in pattern.stitches:
            out.write("%s,%s,%s\n" % (number(x), number(y), command(c)))
        for thread in pattern.threadlist:
            out.write("THREAD %s,%s,%s\n" % (thread.hex_color(), thread.description or "", thread.catalog_number or ""))


def main():
    for name in FILES:
        path = os.path.join(HERE, name)
        if not os.path.exists(path):
            import urllib.request
            urllib.request.urlretrieve(SAMPLES + name, path)
        pattern = p.read(path)
        dump(pattern, path + ".stitches.txt")
        print(name, len(pattern.stitches), "entries", len(pattern.threadlist), "threads")


if __name__ == "__main__":
    sys.exit(main())
