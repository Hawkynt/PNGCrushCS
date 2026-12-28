"""Makes the Type 1 fonts the tests read, and captures how FreeType reads each of them.

    python3 make_fixtures.py [DIRECTORY]

The fonts are written here from scratch, as chapters 2 to 8 of the Adobe Type 1 Font Format and Adobe's Technical
Note #5015 lay them out; nothing is taken from a font somebody else drew. The outlines beside them come from
FreeType through freetype-py, at 1000 pixels to the em and without hints, so that a font unit is a pixel. FreeType
cuts a point off to whole font units. One line for every glyph, "name advance | M x,y  L x,y  C x,y x,y x,y  Z".
"""

import os
import struct
import sys

import freetype


def encrypt(plain, key, lead):
    out = bytearray()
    for value in lead + plain:
        value ^= key >> 8
        out.append(value)
        key = ((value + key) * 52845 + 22719) & 0xFFFF
    return bytes(out)


OPERATORS = {
    "hstem": [1], "vstem": [3], "vmoveto": [4], "rlineto": [5], "hlineto": [6], "vlineto": [7], "rrcurveto": [8],
    "closepath": [9], "callsubr": [10], "return": [11], "hsbw": [13], "endchar": [14], "rmoveto": [21],
    "hmoveto": [22], "vhcurveto": [30], "hvcurveto": [31], "dotsection": [12, 0], "vstem3": [12, 1],
    "hstem3": [12, 2], "seac": [12, 6], "sbw": [12, 7], "div": [12, 12], "callothersubr": [12, 16], "pop": [12, 17],
    "setcurrentpoint": [12, 33],
}


def charstring(source):
    out = bytearray()
    for word in source.split():
        if word in OPERATORS:
            out += bytes(OPERATORS[word])
            continue
        value = int(word)
        if -107 <= value <= 107:
            out.append(value + 139)
        elif 108 <= value <= 1131:
            out += bytes([247 + ((value - 108) >> 8), (value - 108) & 255])
        elif -1131 <= value <= -108:
            out += bytes([251 + ((-value - 108) >> 8), (-value - 108) & 255])
        else:
            out += b"\xff" + struct.pack(">i", value)
    return bytes(out)


# Entries 0 to 2 are flex, 3 is hint replacement, 4 replaces hints by the subroutine it is given: chapter 8.
SUBRS = [
    "3 0 callothersubr pop pop setcurrentpoint return",
    "0 1 callothersubr return",
    "0 2 callothersubr return",
    "return",
    "1 3 callothersubr pop callsubr return",
    "0 20 hstem 700 20 hstem return",
]

GLYPHS = {
    ".notdef": "0 500 hsbw endchar",
    "A": "20 700 hsbw 0 20 hstem 0 hmoveto 660 hlineto -330 700 rlineto closepath -100 -500 rmoveto 100 220 rlineto 100 -220 rlineto closepath endchar",
    "O": "50 800 hsbw 350 vmoveto 200 150 150 200 vhcurveto 200 150 -150 -200 hvcurveto -200 -150 -150 -200 vhcurveto"
         " -200 -150 150 200 hvcurveto closepath endchar",
    # Flex: a reference point and six points between OtherSubrs 1 and 0, then where the pen is.
    "flex": "50 700 hsbw 300 vmoveto 1 callsubr 300 0 rmoveto 2 callsubr -200 0 rmoveto 2 callsubr 100 10 rmoveto"
            " 2 callsubr 100 0 rmoveto 2 callsubr 100 0 rmoveto 2 callsubr 100 -10 rmoveto 2 callsubr 100 0 rmoveto"
            " 2 callsubr 50 650 300 0 callsubr 200 vlineto -600 hlineto closepath endchar",
    "hints": "50 600 hsbw 5 4 callsubr 0 hmoveto 500 hlineto 700 vlineto -500 hlineto closepath 0 3 0 3 0 3 hstem3 dotsection endchar",
    "sbw": "60 40 600 0 sbw 0 hmoveto 400 hlineto 400 vlineto -400 hlineto closepath endchar",
    "div": "3 3 div 1002 2 div hsbw 1 4 div hmoveto 801 2 div hlineto 40001 100 div vlineto -801 2 div hlineto closepath endchar",
    "acute": "100 300 hsbw 550 vmoveto 60 hlineto 60 150 rlineto -80 hlineto closepath endchar",
    "Aacute": "20 700 hsbw 100 320 170 65 194 seac",
    "": "0 250 hsbw 0 hmoveto 100 hlineto 100 vlineto closepath endchar",
    "open": "30 400 hsbw 10 vmoveto 300 0 rlineto 0 300 rlineto endchar",
}

# Two masters: every blended number is its value in the first and how far the second is from it.
BLEND_SUBRS = SUBRS + ["2 %d callothersubr pop return" % 14] + [
    "%d %d callothersubr %s return" % (2 * n, op, "pop " * n) for n, op in ((2, 15), (3, 16), (4, 17), (6, 18))
]
BLEND_GLYPHS = {
    ".notdef": "0 500 hsbw endchar",
    "l": "50 300 12 200 7 callsubr hsbw 0 hmoveto 100 60 6 callsubr hlineto 700 vlineto -100 -60 6 callsubr hlineto closepath endchar",
    "o": "50 700 hsbw 300 vmoveto 0 100 50 0 40 8 8 callsubr 100 100 0 10 -20 4 8 callsubr rrcurveto"
         " 100 100 50 150 8 4 -8 -4 9 callsubr hvcurveto"
         " 0 -100 -50 -100 -100 -50 0 -40 10 0 20 0 10 callsubr rrcurveto closepath endchar",
}


def font(name, glyphs, subrs, *, len_iv=4, matrix="0.001 0 0 0.001 0 0", encoding=None, header="", eol="\n", trailer=True, private=""):
    clear = ["%%!PS-AdobeFont-1.0: %s 001.000" % name, "%Made for the tests of PNGCrushCS", "12 dict begin",
             "/FontInfo 9 dict dup begin", "/version (001.000) readonly def", "/FullName (%s \\(made\\)) readonly def" % name,
             "/FamilyName (Fixture \\344) readonly def", "/Weight (Regular) readonly def", "/ItalicAngle 0 def",
             "/isFixedPitch false def"] + ([header] if header else []) + ["end readonly def", "/FontName /%s def" % name]
    if encoding is None:
        clear.append("/Encoding StandardEncoding def")
    else:
        clear += ["/Encoding 256 array", "0 1 255 {1 index exch /.notdef put} for"]
        clear += ["dup %d /%s put" % pair for pair in encoding] + ["readonly def"]
    clear += ["/PaintType 0 def", "/FontType 1 def"]
    if "Blend" in header:
        clear.append("/WeightVector [0.25 0.75] def")
        clear.append("/$Blend {0.75 mul add} bind def")
    clear += ["/FontMatrix [%s] readonly def" % matrix, "/FontBBox {0 0 800 800} readonly def"]
    if "Blend" in header:
        clear.append("/Blend 3 dict dup begin /FontBBox{{0 0}{0 0}{800 800}{800 800}}def /Private 14 dict def end def")
    clear += ["currentdict end", "currentfile eexec", ""]

    def binary(source):
        code = charstring(source)
        return encrypt(code, 4330, b"\0" * len_iv) if len_iv >= 0 else code

    secret = bytearray(b"dup /Private 12 dict dup begin\n/RD {string currentfile exch readstring pop} executeonly def\n"
                       b"/ND {noaccess def} executeonly def\n/NP {noaccess put} executeonly def\n/BlueValues [-10 0 700 710] def\n"
                       b"/MinFeature {16 16} def\n/password 5839 def\n")
    if len_iv != 4:
        secret += b"/lenIV %d def\n" % len_iv
    secret += private.encode()
    secret += b"/OtherSubrs [{}{}{}{pop 3}] def\n/Subrs %d array\n" % len(subrs)
    for index, source in enumerate(subrs):
        code = binary(source)
        secret += b"dup %d %d RD " % (index, len(code)) + code + b" NP\n"
    secret += b"ND\n2 index /CharStrings %d dict dup begin\n" % len(glyphs)
    for glyph, source in glyphs.items():
        code = binary(source)
        secret += b"/%s %d RD " % (glyph.encode(), len(code)) + code + b" ND\n"
    secret += b"end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n"
    cipher = encrypt(bytes(secret), 55665, b"\0\0\0\0")
    end = ((("0" * 64) + "\n") * 8 + "cleartomark\n") if trailer else ""
    return "\n".join(clear).replace("\n", eol).encode("latin-1"), cipher, end.replace("\n", eol).encode()


def pfb(parts):
    clear, cipher, end = parts
    out = bytearray()
    for kind, data in ((1, clear), (2, cipher), (1, end)):
        out += struct.pack("<BBI", 0x80, kind, len(data)) + data
    return bytes(out) + b"\x80\x03"


def pfb_split(parts):
    clear, cipher, end = parts
    out = bytearray()
    for kind, data in ((1, clear[:100]), (1, clear[100:]), (2, cipher[:777]), (2, cipher[777:]), (1, end)):
        out += struct.pack("<BBI", 0x80, kind, len(data)) + data
    return bytes(out) + b"\x80\x03"


def pfa(parts):
    clear, cipher, end = parts
    digits = cipher.hex()
    return clear + "".join(digits[i:i + 64] + "\n" for i in range(0, len(digits), 64)).encode() + end


def capture(path, target):
    face = freetype.Face(path)
    face.set_char_size(1000 * 64, 0, 72, 72)

    def at(point):
        return " %r,%r" % (point.x / 64, point.y / 64)

    lines = ["# %s, FreeType %d.%d.%d" % ((os.path.basename(path),) + freetype.version())]
    for index in range(face.num_glyphs):
        face.load_glyph(index, freetype.FT_LOAD_NO_HINTING | freetype.FT_LOAD_NO_BITMAP)
        out = []

        def move(point, _):
            out.append(("Z " if out else "") + "M" + at(point))

        face.glyph.outline.decompose(None, move, lambda p, _: out.append("L" + at(p)), None,
                                     lambda a, b, c, _: out.append("C" + at(a) + at(b) + at(c)))
        if out:
            out.append("Z")
        lines.append("%s %r | %s" % (face.get_glyph_name(index).decode(), face.glyph.linearHoriAdvance / 65536, " ".join(out)))
    with open(target, "w", encoding="ascii", newline="\n") as file:
        file.write("\n".join(lines) + "\n")


def main():
    folder = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
    codes = [(65, "A"), (79, "O"), (127, ""), (225, "Aacute")]
    plain = font("Fixture-Plain", GLYPHS, SUBRS)
    blend = "/BlendAxisTypes [/Weight] def\n/BlendDesignPositions [[0] [1]] def\n/BlendDesignMap [[[200 0][900 1]]] def"
    # fontTools passes over sbw, so the font it draws the sheet of does without it.
    shuffled = {name: source for name, source in list(GLYPHS.items())[1:] + list(GLYPHS.items())[:1] if name != "sbw"}
    files = {
        "plain.pfb": pfb(plain),
        "plain.pfa": pfa(plain),
        "plain.t1": b"".join(plain),
        "split.pfb": pfb_split(plain),
        "open-iv.pfb": pfb(font("Fixture-OpenIV", GLYPHS, SUBRS, len_iv=-1, encoding=codes)),
        "short-iv.pfb": pfb(font("Fixture-ShortIV", GLYPHS, SUBRS, len_iv=0, eol="\r")),
        "slanted.pfa": pfa(font("Fixture-Slanted", GLYPHS, SUBRS, matrix="0.0005 0 0.0001 0.0005 0.01 0.02")),
        "masters.pfb": pfb(font("Fixture-Masters", BLEND_GLYPHS, BLEND_SUBRS, header=blend)),
        "notdef-last.pfb": pfb(font("Fixture-Last", shuffled, SUBRS)),
        "no-trailer.t1": b"".join(font("Fixture-NoTrailer", GLYPHS, SUBRS, trailer=False)),
    }
    for name, data in files.items():
        with open(os.path.join(folder, name), "wb") as file:
            file.write(data)
        if name not in ("plain.pfa", "plain.t1", "split.pfb"):
            capture(os.path.join(folder, name), os.path.join(folder, name + ".outlines.txt"))
    # fontTools' own test fonts lie here as they are; only what FreeType reads of them is written.
    for name in ("TestT1-Regular.pfa", "TestT1-Regular.pfb", "TestT1-ellipsis-hinted.pfa", "TestT1-weird-zeros.pfa"):
        capture(os.path.join(folder, name), os.path.join(folder, name + ".outlines.txt"))


if __name__ == "__main__":
    main()
