"""Draws an OpenType or Type 1 font as the glyph sheet FileFormat.TrueType/OpenTypeCff render, without them.

The outlines come from fontTools (MIT) - its own sfnt, CFF, CFF2 and glyf readers, through a
DecomposingRecordingPen at the default instance - and are filled here by a scanline rasteriser of
our own with exact horizontal coverage and eight sub-scanlines a pixel, under the non-zero rule.
Nothing in it is shared with the C# reader or the C# rasteriser, which is the point: it is the
independent party the sheet is held to.

The layout is the one TrueTypeRenderer states: the first 256 glyphs in glyph order, sixteen to a
row, cells of 48 pixels, the em taking 0.78 of a cell, the baseline 0.22 of a cell up from its
bottom, ink black on white paper.

    python3 fonttools_sheet.py sheet FONT OUT.png      the sheet, as an RGB PNG
    python3 fonttools_sheet.py outlines FONT OUT.txt   every glyph's outline and advance, as text

A Type 1 font (.pfb, .pfa) has its glyphs in stored order, but .notdef first; its outlines come from t1Lib.

A number after OUT chooses the font of a collection; without one it is the first.
"""

import struct
import sys
import zlib

import numpy as np
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.ttLib import TTFont

SHEET_GLYPHS = 256
COLUMNS = 16
CELL = 48
EM_FRACTION = 0.78
BASELINE_FRACTION = 0.22
SUBLINES = 8
CURVE_STEPS = 24


class Type1Font:
    """A Type 1 font with as much of TTFont's face as is needed here."""

    def __init__(self, path):
        from fontTools.t1Lib import T1Font

        self.font = T1Font(path, encoding="latin-1")
        self.units_per_em = 1 / self.font["FontMatrix"][0]

    def getGlyphSet(self):
        return self.font.getGlyphSet()

    def getGlyphOrder(self):
        return sorted(self.getGlyphSet().keys(), key=lambda name: name != ".notdef")


def open_font(path, number):
    with open(path, "rb") as file:
        start = file.read(2)
    return Type1Font(path) if start in (b"\x80\x01", b"%!") else TTFont(path, fontNumber=number)


def glyph_operations(font, limit=None):
    glyph_set = font.getGlyphSet()
    order = font.getGlyphOrder()
    for name in order[:limit]:
        pen = DecomposingRecordingPen(glyph_set)
        glyph_set[name].draw(pen)
        yield name, glyph_set[name].width, pen.value


def write_outlines(font, path):
    with open(path, "w", encoding="ascii", newline="\n") as out:
        out.write("# gid advance | operations; M x y, L x y, C x1 y1 x2 y2 x3 y3, Z - fontTools %s\n" % __import__("fontTools").version)
        for gid, (_, width, operations) in enumerate(glyph_operations(font)):
            parts = []
            for operator, points in operations:
                code = {"moveTo": "M", "lineTo": "L", "curveTo": "C", "closePath": "Z", "endPath": "Z", "qCurveTo": "Q"}[operator]
                parts.append(code + "".join(" %r %r" % (float(x), float(y)) for x, y in points))
            out.write("%d %r | %s\n" % (gid, float(width), " ".join(parts)))


def _flatten(operations, place):
    """Turns pen operations into closed polylines in raster space."""
    polygons, current, start = [], [], None
    for operator, points in operations:
        if operator == "moveTo":
            if len(current) > 1:
                polygons.append(current)
            start = place(*points[0])
            current = [start]
        elif operator == "lineTo":
            current.append(place(*points[0]))
        elif operator == "curveTo":
            (x0, y0) = current[-1]
            (x1, y1), (x2, y2), (x3, y3) = (place(*p) for p in points)
            for step in range(1, CURVE_STEPS + 1):
                t = step / CURVE_STEPS
                u = 1 - t
                current.append((
                    u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3,
                    u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3,
                ))
        elif operator == "qCurveTo":
            # TrueType quadratic runs: implied on-curve points between consecutive off-curve ones.
            controls = [place(*p) for p in points[:-1]]
            end = place(*points[-1])
            (x0, y0) = current[-1]
            for i, (cx, cy) in enumerate(controls):
                if i + 1 < len(controls):
                    nx, ny = (cx + controls[i + 1][0]) / 2, (cy + controls[i + 1][1]) / 2
                else:
                    nx, ny = end
                for step in range(1, CURVE_STEPS + 1):
                    t = step / CURVE_STEPS
                    u = 1 - t
                    current.append((u * u * x0 + 2 * u * t * cx + t * t * nx, u * u * y0 + 2 * u * t * cy + t * t * ny))
                x0, y0 = nx, ny
        elif operator in ("closePath", "endPath"):
            if len(current) > 1:
                polygons.append(current)
            current = []
    if len(current) > 1:
        polygons.append(current)
    return polygons


def _fill(coverage, polygons):
    """Adds the non-zero coverage of closed polylines to a float raster."""
    edges = []
    for polygon in polygons:
        for i in range(len(polygon)):
            (x0, y0), (x1, y1) = polygon[i], polygon[(i + 1) % len(polygon)]
            if y0 == y1:
                continue
            edges.append((x0, y0, x1, y1, 1.0 if y1 > y0 else -1.0))
    if not edges:
        return
    e = np.array(edges, dtype=np.float64)
    ymin, ymax = np.minimum(e[:, 1], e[:, 3]), np.maximum(e[:, 1], e[:, 3])
    height, width = coverage.shape
    top, bottom = max(int(np.floor(ymin.min())), 0), min(int(np.ceil(ymax.max())), height)
    boundaries = np.arange(width + 1, dtype=np.float64)
    for row in range(top, bottom):
        for sub in range(SUBLINES):
            y = row + (sub + 0.5) / SUBLINES
            active = (ymin <= y) & (y < ymax)
            if not active.any():
                continue
            a = e[active]
            xs = a[:, 0] + (y - a[:, 1]) * (a[:, 2] - a[:, 0]) / (a[:, 3] - a[:, 1])
            order = np.argsort(xs, kind="stable")
            xs, winding = xs[order], np.cumsum(a[order, 4])
            inside = winding[:-1] != 0
            if not inside.any():
                continue
            starts, ends = xs[:-1][inside], xs[1:][inside]
            area = np.clip(boundaries[:, None], starts[None, :], ends[None, :]) - starts[None, :]
            cumulative = area.sum(axis=1)
            coverage[row] += np.diff(cumulative) / SUBLINES


def write_sheet(font, path):
    units_per_em = font.units_per_em if isinstance(font, Type1Font) else font["head"].unitsPerEm
    glyphs = list(glyph_operations(font, SHEET_GLYPHS))
    count = len(glyphs)
    columns = min(COLUMNS, count)
    rows = (count + COLUMNS - 1) // COLUMNS
    width, height = columns * CELL, rows * CELL
    coverage = np.zeros((height, width), dtype=np.float64)
    scale = CELL * EM_FRACTION / units_per_em
    for index, (_, _, operations) in enumerate(glyphs):
        column, row = index % COLUMNS, index // COLUMNS
        origin_x = column * CELL + CELL * (1 - EM_FRACTION) / 2
        origin_y = (row + 1) * CELL - CELL * BASELINE_FRACTION
        polygons = _flatten(operations, lambda x, y: (origin_x + x * scale, origin_y - y * scale))
        _fill(coverage, polygons)
    ink = np.clip(coverage, 0.0, 1.0)
    grey = np.round(255.0 * (1.0 - ink)).astype(np.uint8)
    rgb = np.repeat(grey[:, :, None], 3, axis=2)
    raw = b"".join(b"\x00" + rgb[y].tobytes() for y in range(height))

    def chunk(tag, body):
        return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body) & 0xFFFFFFFF)

    with open(path, "wb") as out:
        out.write(b"\x89PNG\r\n\x1a\n")
        out.write(chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)))
        out.write(chunk(b"IDAT", zlib.compress(raw, 9)))
        out.write(chunk(b"IEND", b""))


def main(argv):
    if len(argv) not in (4, 5) or argv[1] not in ("sheet", "outlines"):
        sys.stderr.write(__doc__)
        return 2
    font = open_font(argv[2], int(argv[4]) if len(argv) == 5 else 0)
    if argv[1] == "sheet":
        write_sheet(font, argv[3])
    else:
        write_outlines(font, argv[3])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
