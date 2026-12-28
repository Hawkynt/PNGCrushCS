"""Builds the fixtures in this folder. See PROVENANCE.txt.

    python3 make_fixtures.py LiberationSerif-Italic.ttf DIRECTORY-WITH-woff2_compress-AND-woff2_decompress
"""

import io
import os
import shutil
import subprocess
import sys
import tempfile

import brotli  # noqa: F401 - fontTools needs it for WOFF2 and says so late
from fontTools import subset
from fontTools.ttLib import TTFont, TTCollection
from fontTools.ttLib.woff2 import WOFF2FlavorData
from fontTools.ttLib.sfnt import WOFFFlavorData

HERE = os.path.dirname(os.path.abspath(__file__))
FORMATS = os.path.dirname(os.path.dirname(HERE))
METADATA = ('<?xml version="1.0" encoding="UTF-8"?>\n<metadata version="1.0"><description><text>'
            'Prüffont für WOFF</text></description></metadata>\n').encode("utf-8")
PRIVATE = bytes(range(1, 8))


def here(name):
    return os.path.join(HERE, name)


def run(script, *arguments, output=None):
    result = subprocess.run([sys.executable, "-I", script, *arguments], check=True, capture_output=True, text=True).stdout
    if output:
        output.write(result)


def make_outlines(source):
    """A few glyphs with instructions and composites, one that overlaps itself, and one whose box is not its own."""
    options = subset.Options()
    options.hinting = True
    options.notdef_outline = True
    options.layout_features = []
    options.name_IDs = []
    font = TTFont(source, recalcTimestamp=False, recalcBBoxes=False)
    cutter = subset.Subsetter(options)
    cutter.populate(text=" AOgi1.,;ÄÅéïõ½¾")
    cutter.subset(font)
    name = font["name"]
    name.names = []
    for number, text in ((1, "Fixture Outlines"), (2, "Regular"), (4, "Fixture Outlines"), (6, "FixtureOutlines-Regular")):
        name.setName(text, number, 3, 1, 0x409)
    glyf = font["glyf"]
    glyf["A"].expand(glyf)
    glyf["A"].flags[0] |= 0x40
    glyf["O"].expand(glyf)
    glyf["O"].xMin -= 3
    font.save(here("outlines.ttf"))


def flavoured(source, flavor, target, data):
    font = TTFont(source, recalcTimestamp=False, recalcBBoxes=False)
    font.flavor = flavor
    data.metaData, data.privData, data.majorVersion, data.minorVersion = METADATA, PRIVATE, 3, 7
    font.flavorData = data
    font.save(target)


def google(tools, source, target):
    with tempfile.TemporaryDirectory() as folder:
        copy = os.path.join(folder, "font.ttf")
        shutil.copy(source, copy)
        subprocess.run([os.path.join(tools, "woff2_compress"), copy], check=True, capture_output=True)
        shutil.copy(os.path.join(folder, "font.woff2"), target)


def main(source, tools):
    make_outlines(source)
    flavoured(here("outlines.ttf"), "woff", here("outlines.woff"), WOFFFlavorData())
    # fontTools leaves side bearings out of hmtx, Google does not.
    data = WOFF2FlavorData(transformedTables=("glyf", "loca", "hmtx"))
    flavoured(here("outlines.ttf"), "woff2", here("outlines-hmtx.woff2"), data)
    google(tools, here("outlines.ttf"), here("outlines.woff2"))
    google(tools, os.path.join(FORMATS, "OpenTypeCff", "Fixtures", "hints-flex-seac.otf"), here("cff.woff2"))

    # Two fonts with the same outlines and different names, and one with charstrings.
    second = TTFont(here("outlines.ttf"), recalcTimestamp=False, recalcBBoxes=False)
    second["name"].setName("Fixture Outlines Two", 4, 3, 1, 0x409)
    collection = TTCollection()
    collection.fonts = [
        TTFont(here("outlines.ttf"), recalcTimestamp=False, recalcBBoxes=False), second,
        TTFont(os.path.join(FORMATS, "OpenTypeCff", "Fixtures", "hints-flex-seac.otf"), recalcTimestamp=False),
    ]
    collection.save(here("shared.ttc"))
    google(tools, here("shared.ttc"), here("shared.woff2"))

    with open(here("tables.tsv"), "w", encoding="ascii", newline="\n") as out:
        for name in sorted(os.listdir(HERE)):
            if name.endswith(".woff2"):
                with tempfile.TemporaryDirectory() as folder:
                    shutil.copy(here(name), os.path.join(folder, "font.woff2"))
                    subprocess.run([os.path.join(tools, "woff2_decompress"), os.path.join(folder, "font.woff2")], check=True, capture_output=True)
                    run(here("font_tables.py"), "--name", name, os.path.join(folder, "font.ttf"), output=out)
            elif name.endswith((".woff", ".ttc", ".ttf")):
                run(here("font_tables.py"), here(name), output=out)

    sheet = os.path.join(FORMATS, "OpenTypeCff", "Fixtures", "fonttools_sheet.py")
    for number in range(3):
        run(sheet, "sheet", here("shared.ttc"), here("shared.%d.sheet.png" % number), str(number))


if __name__ == "__main__":
    main(*sys.argv[1:])
