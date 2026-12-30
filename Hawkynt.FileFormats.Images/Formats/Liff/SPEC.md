# Openlab LIFF (`.liff`)

The Layered Image File Format of Improvision's Openlab (later PerkinElmer): several planes in one file, each a tag
with its name and type. Issue #729.

## Sources

* Rung 2, description only: Bio-Formats `OpenlabReader` (GPL-2.0-or-later). Nothing was copied; the layout below is
  what that reader takes from a file, written down and then implemented from this page.
* No licence-compatible reader, no format description and no public sample were found (the OME sample server did not
  answer). Bio-Formats 9.0.0 `showinf` is the oracle for every file written or laid out here.
* LZO1X: the repository's own decoder and encoder (`Codecs/Cscd/Lzo1x.cs`, moved from the video library).

## Layout

Big-endian throughout.

| Offset | Size | Meaning |
|--------|------|---------|
| 0 | 4 | `00 00 FF FF` |
| 4 | 4 | `impr` |
| 8 | 4 | version: 2 or 5 |
| 12 | 2 | number of planes |
| 14 | 2 | ID seed |
| 16 | 4 | offset of the first tag |

Tags follow one another; each names the offset of the next. A tag header is

| Field | Version 2 | Version 5 |
|-------|-----------|-----------|
| tag | u16 | u16 |
| sub-tag | u16 | u16 |
| offset of the next tag | u32 | u64 |
| format | 4 characters (`PICT` for a PICT plane) | 4 characters |
| unused | 4 | 8 |

Bio-Formats steps back a byte at a time while the tag it lands on is outside 67 to 76; so does this reader, but never
back past the tag before.

### Image tags (67, 68)

After the header: 24 bytes, the volume type (u16), 16 bytes, then the plane's name as a C string in a 256-byte field.
The plane starts right after (298 bytes past the tag header).

| Volume type | Meaning | Read as |
|-------------|---------|---------|
| 1, 2, 5 | 1 bit, 4 greys, 256 greys | 8-bit grey; 256 greys stored inverted (Mac: 0 is white) |
| 6 | 256 colours | 8-bit indices, stored inverted, into a table of 257 × 8 bytes that ends the tag: per entry 2 bytes, then red, green, blue as u16 (top byte used), the last colour first; both turned round when read |
| 4, 7, 8 | 16 colours, 16-bit and 24-bit colour | RGB |
| 3, 9 … 16 | 16 greys, 9 to 16 bit deep grey | 16-bit grey |

Version 2: the plane is a QuickDraw picture without its 512-byte preamble (size word, frame top, left, bottom, right,
then the opcodes). Bio-Formats gives raw planes of version 2 only when the format is not `PICT` and reads them from
the frame itself; that reading is not followed here, such a plane is refused.

Version 5: width (u32), height (u32), 8 bytes, then the LZO1X stream. Unpacked, the rows are

* at least 4 bytes a pixel: 4 bytes a pixel, the colour in the last three, rows of width + 4 pixels;
* otherwise rows of `length / height` bytes when that is 16 more than a row's bytes, else rows packed. Samples are
  1 byte (grey, indices), 3 (RGB, interleaved) or 2 (deep grey, big-endian).

Planes of the same size and type (deep greys of any depth count as one type) make one stack, as in Bio-Formats; a
plane named `Original Image` never starts a stack of its own there.

Bio-Formats reads no more than twice the plane's bytes (width × height × bytes a sample × samples) of either the
QuickDraw picture or the LZO1X stream, so it fails on pictures too small to carry their own overhead within that.

### Calibration tag (69)

4 bytes, units (i16; 3 means the values are in thousandths), 12 bytes, X and Y calibration (float).

## Writer

Version 5, as Bio-Formats reads it: one image tag (67, sub-tag 0, format `LZO `) a plane, the file header pointing at
the first; 8-bit grey as 256 greys (inverted), 16-bit grey as deep grey 16, everything else as 24-bit colour with
packed rows of 3 bytes; a 256-colour plane is kept as one, its table at its end. Version 2 on request: each plane a
QuickDraw picture written by `PictWriter`, 24-bit colour or 256 colours; a 256-colour plane ends with the 257 × 8-byte
table as well, since Bio-Formats reads it from every such plane.
