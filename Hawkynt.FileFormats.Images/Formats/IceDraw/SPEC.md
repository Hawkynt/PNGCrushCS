# iCE Draw (`.idf`)

Issue #1013. Read and write. A VGA text screen with its font and its colours, packed, as iCE Draw 1.4 saves it.

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/icedraw.c` and
  [FFmpeg](https://github.com/FFmpeg/FFmpeg) 8.0 (LGPL-2.1-or-later) `libavformat/bintext.c`, `libavcodec/bintext.c`.
- SAUCE: see [Binary Text](../BinaryText/SPEC.md#sauce).

## Layout

| Offset | Size | Content |
|---|---|---|
| 0 | 4 | `04 31 2E 34` |
| 4 | 8 | `u16` left, top, right, bottom of the window, little-endian, both ends included; 0, 0, 79, 21 in every known file |
| 12 | varies | packed cells |
| end − 4144 | 4096 | font: 256 characters of 8×16, a byte a row, highest bit left |
| end − 48 | 48 | 16 colours, red, green, blue, 0 to 63 each |
| | | optional: `1A`, SAUCE |

A row has right − left + 1 cells. The number of rows follows from the cells; bottom does not tell it.

## Packed cells

- `01 00`, count, any byte, character, attribute: the cell, count times. A run may go on into the next row.
- Anything else: character, attribute.

Cells of character 0 and attribute 0 fill the count up to a multiple of 128, so the last row may not be whole.

A cell of character 1 is always written as a run. Attributes and levels are as in [Artworx](../Artworx/SPEC.md#colours), the
16 colours are used in their order.

## Reading and writing here

- FFmpeg counts the rows from the packed bytes and so loses some, leaves out a last cell that is not in a run, and takes font
  and colours from the wrong place where SAUCE follows.
  libansilove takes every character 1 for the start of a run, whatever its attribute is.
- A last row that is not whole is left out if it is filler. If it is not, or if a run is cut off or a level above 63, the file is
  refused.
- A window whose left is not 0 is a hypothesis: no file has one.
- Written files are 80 cells wide and have a font and colours made for the picture, as in Artworx. The last cell is a run,
  and there is no filler, which would show as an empty row where it is longer than one.
