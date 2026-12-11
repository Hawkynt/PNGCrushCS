"""Builds the OpenType/CFF fixtures and captures what fontTools reads out of them.

    python3 make_fixtures.py PATH/TO/cmunbxo.otf

cmunbxo.otf is CMU Bright Bold Oblique (Computer Modern Unicode, Andrey V. Panov, SIL Open Font
License 1.1), as https://sembiance.com/fileFormatSamples/font/otf/cmunbxo.otf serves it. Every
fixture is built with fontTools (MIT) and every expected value beside it comes from fontTools too:
the outlines through a DecomposingRecordingPen, the sheets through fonttools_sheet.py. See
PROVENANCE.txt.
"""

import os
import sys

from fontTools.cffLib import FDArrayIndex, FDSelect, FontDict, PrivateDict, SubrsIndex
from fontTools.designspaceLib import AxisDescriptor, DesignSpaceDocument, SourceDescriptor
from fontTools.fontBuilder import FontBuilder
from fontTools.misc.psCharStrings import T2CharString
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.pens.transformPen import TransformPen
from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont
from fontTools import varLib

import fonttools_sheet

HERE = os.path.dirname(os.path.abspath(__file__))


def out(name):
    return os.path.join(HERE, name)


def rename(font, family, postscript):
    """Takes the reserved Computer Modern Unicode names off a modified copy, as the OFL asks."""
    names = font["name"]
    for record in list(names.names):
        if record.nameID in (1, 3, 4, 6, 16, 17, 18, 21, 22):
            names.removeNames(nameID=record.nameID)
    names.setName(family, 1, 3, 1, 0x409)
    names.setName("Bold Oblique", 2, 3, 1, 0x409)
    names.setName(postscript + ";fixture", 3, 3, 1, 0x409)
    names.setName(family + " Bold Oblique", 4, 3, 1, 0x409)
    names.setName(postscript, 6, 3, 1, 0x409)
    if "CFF " in font:
        cff = font["CFF "].cff
        cff.fontNames = [postscript]
        top = cff.topDictIndex[0]
        top.FullName = family + " Bold Oblique"
        top.FamilyName = family


def bright_subset(source):
    """The first two hundred glyphs of a real, subroutinised CFF font, renamed."""
    font = TTFont(source)
    options = Options()
    options.glyph_names = True
    options.notdef_outline = True
    options.name_IDs = ["*"]
    options.name_languages = ["*"]
    options.layout_features = []
    options.drop_tables += ["FFTM", "TeX ", "GDEF", "GPOS", "GSUB"]
    options.desubroutinize = False
    subsetter = Subsetter(options)
    subsetter.populate(gids=list(range(200)))
    subsetter.subset(font)
    rename(font, "Fixture Bright Subset", "FixtureBrightSubset-BoldOblique")
    assert len(font.getGlyphOrder()) == 200, len(font.getGlyphOrder())
    font.save(out("bright-subset.otf"))


def _builder(names, upem=1000):
    fb = FontBuilder(upem, isTTF=False)
    fb.setupGlyphOrder(names)
    return fb


def _finish(fb, family, charstrings, advances, cmap):
    fb.setupCharacterMap(cmap)
    fb.setupCFF(family.replace(" ", ""), {"FullName": family, "FamilyName": family}, charstrings, {})
    fb.setupHorizontalMetrics({name: (advances[name], 0) for name in advances})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": family, "styleName": "Regular"})
    fb.setupOS2(sTypoAscender=800, usWinAscent=800, usWinDescent=200)
    fb.setupPost()


def hints_flex_seac():
    """Hand-written Type 2 charstrings: hint masks, counter masks, every flex, seac, subroutines."""
    names = [".notdef", "A", "acute", "Aacute", "B", "C", "D"]
    fb = _builder(names)
    charstrings = {
        # A box, with the width given against nominalWidthX.
        ".notdef": [500, 50, 0, "rmoveto", 400, 700, -400, "hlineto", "endchar"],
        # Stems by hstemhm and vstemhm, then a hintmask and a cntrmask over all three of them.
        "A": [600, 0, 50, 600, 50, "hstemhm", 100, 80, "vstemhm",
              "hintmask", bytes([0xE0]), 20, 0, "rmoveto", 280, 700, "rlineto",
              "cntrmask", bytes([0xA0]), 280, -700, "rlineto", -120, 0, "rlineto",
              "hintmask", bytes([0xC0]), -160, 420, -160, -420, "rlineto", "endchar"],
        # Vertical stems given implicitly by the operands in front of the first hintmask.
        "acute": [300, 200, 60, "hstemhm", 120, 40, 200, 30, "hintmask", bytes([0xF0]),
                  120, 560, "rmoveto", 160, 120, -40, 20, -150, -110, "rlineto", "endchar"],
        # The accented letter as a seac: the base and the accent by StandardEncoding code.
        "Aacute": [600, 80, 140, 65, 194, "endchar"],
        # flex and hflex.
        "B": [600, 40, 100, "rmoveto",
              100, 50, 100, 50, 100, 0, 100, -50, 100, -50, 100, 0, 50, "flex",
              0, 400, "rlineto",
              -100, -100, 60, -100, -100, -100, -100, "hflex",
              "endchar"],
        # hflex1 and flex1, the last ending horizontally and then vertically.
        "C": [600, 40, 100, "rmoveto",
              100, 40, 100, 20, 100, 100, 100, -20, 100, "hflex1",
              0, 300, "rlineto",
              -100, 30, -100, 20, -100, 0, -100, -20, -80, -30, -10, "flex1",
              "endchar"],
        # Subroutines, local and global, nested.
        "D": [600, 40, 0, "rmoveto", -107, "callsubr", -107, "callgsubr", "endchar"],
    }
    programs = {name: T2CharString(program=program) for name, program in charstrings.items()}
    advances = {".notdef": 500, "A": 600, "acute": 300, "Aacute": 600, "B": 600, "C": 600, "D": 600}
    _finish(fb, "Fixture Hints", programs, advances, {0x41: "A", 0xB4: "acute", 0xC1: "Aacute", 0x42: "B", 0x43: "C", 0x44: "D"})

    cff = fb.font["CFF "].cff
    top = cff.topDictIndex[0]
    private = top.Private
    local = SubrsIndex()
    local.append(T2CharString(program=[500, 0, "rlineto", 0, 300, "rlineto", -107 + 1, "callsubr", "return"], private=private, globalSubrs=cff.GlobalSubrs))
    local.append(T2CharString(program=[-200, 100, -100, 0, -200, -100, "rrcurveto", "return"], private=private, globalSubrs=cff.GlobalSubrs))
    private.Subrs = local
    cff.GlobalSubrs.append(T2CharString(program=[0, -100, "rmoveto", 300, 0, 0, 50, "rlineto", "return"], private=private, globalSubrs=cff.GlobalSubrs))
    for name in names:
        top.CharStrings[name].private = private
        top.CharStrings[name].globalSubrs = cff.GlobalSubrs
    fb.font.save(out("hints-flex-seac.otf"))


def cid_keyed():
    """A CID-keyed CFF: two font DICTs, each with its own Private DICT, widths and local Subrs."""
    count = 12
    names = [".notdef"] + ["cid%05d" % cid for cid in range(1, count)]
    fb = _builder(names)
    programs = {}
    advances = {}
    for gid, name in enumerate(names):
        fd = 0 if gid < 6 else 1
        # Each glyph calls the first local subroutine of its own font DICT, which differ.
        programs[name] = T2CharString(program=[100 + gid * 10, 50 + gid * 5, 0, "rmoveto", -107, "callsubr", "endchar"])
        advances[name] = (600 if fd == 0 else 700) + gid * 10
    _finish(fb, "Fixture CID", programs, advances, {0x30 + gid: names[gid] for gid in range(1, count)})

    cff = fb.font["CFF "].cff
    top = cff.topDictIndex[0]
    top.ROS = ("Adobe", "Identity", 0)
    top.CIDCount = count
    top.CIDFontVersion = 0
    fd_array = FDArrayIndex()
    fd_array.strings = top.strings
    fd_array.GlobalSubrs = cff.GlobalSubrs
    privates = []
    for fd in range(2):
        private = PrivateDict(strings=top.strings)
        private.defaultWidthX = 0
        private.nominalWidthX = 500 if fd == 0 else 600
        subrs = SubrsIndex()
        if fd == 0:
            subrs.append(T2CharString(program=[300, 0, 0, 400, -300, 0, "rlineto", "return"], private=private, globalSubrs=cff.GlobalSubrs))
        else:
            subrs.append(T2CharString(program=[0, 300, 200, 200, 200, -200, 0, -300, "rlineto", "return"], private=private, globalSubrs=cff.GlobalSubrs))
            subrs.append(T2CharString(program=[0, 0, "rlineto", "return"], private=private, globalSubrs=cff.GlobalSubrs))
        private.Subrs = subrs
        font_dict = FontDict(strings=top.strings)
        font_dict.FontName = "FixtureCID-%d" % fd
        font_dict.Private = private
        fd_array.append(font_dict)
        privates.append(private)
    top.FDArray = fd_array
    select = FDSelect()
    select.format = 3
    select.gidArray = [0 if gid < 6 else 1 for gid in range(count)]
    top.FDSelect = select
    del top.Private
    charstrings = top.CharStrings
    for gid, name in enumerate(names):
        fd = select.gidArray[gid]
        program = charstrings[name]
        program.private = privates[fd]
        # The width operand is against the glyph's own font DICT's nominalWidthX.
        program.program[0] = advances[name] - privates[fd].nominalWidthX
        program.bytecode = None
    charstrings.fdArray = fd_array
    charstrings.fdSelect = select
    fb.font.save(out("cid-keyed.otf"))


def cff2_variable():
    """A CFF2 variable font from two masters built out of the subset's outlines, so it carries blends."""
    source = TTFont(out("bright-subset.otf"))
    glyph_set = source.getGlyphSet()
    names = source.getGlyphOrder()[:40]
    masters = []
    for scale in (1.0, 1.25):
        fb = _builder(names)
        programs, advances = {}, {}
        for name in names:
            recording = DecomposingRecordingPen(glyph_set)
            glyph_set[name].draw(recording)
            pen = T2CharStringPen(None, None, CFF2=True)
            recording.replay(TransformPen(pen, (scale, 0, 0, 1, 0, 0)))
            programs[name] = pen.getCharString()
            advances[name] = int(round(glyph_set[name].width * scale))
        fb.setupCharacterMap({})
        fb.setupCFF2(programs)
        fb.setupHorizontalMetrics({name: (advances[name], 0) for name in names})
        fb.setupHorizontalHeader(ascent=800, descent=-200)
        fb.setupNameTable({"familyName": "Fixture Variable", "styleName": "Regular"})
        fb.setupOS2(sTypoAscender=800, usWinAscent=800, usWinDescent=200)
        fb.setupPost()
        masters.append(fb.font)

    document = DesignSpaceDocument()
    axis = AxisDescriptor()
    axis.tag, axis.name, axis.minimum, axis.default, axis.maximum = "wdth", "Width", 100, 100, 125
    document.addAxis(axis)
    for location, font in zip((100, 125), masters):
        master = SourceDescriptor()
        master.font = font
        master.location = {"Width": location}
        document.addSource(master)
    variable, _, _ = varLib.build(document)
    variable.save(out("cff2-variable.otf"))


def capture(name):
    font = TTFont(out(name))
    stem = os.path.splitext(name)[0]
    fonttools_sheet.write_outlines(font, out(stem + ".outlines.txt"))
    fonttools_sheet.write_sheet(font, out(stem + ".sheet.png"))


def main(argv):
    if len(argv) != 2:
        sys.stderr.write(__doc__)
        return 2
    bright_subset(argv[1])
    hints_flex_seac()
    cid_keyed()
    cff2_variable()
    for name in ("bright-subset.otf", "hints-flex-seac.otf", "cid-keyed.otf", "cff2-variable.otf"):
        capture(name)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
