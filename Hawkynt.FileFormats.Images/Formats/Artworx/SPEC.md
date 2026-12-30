# Artworx Data Format (`.adf`)

Issue #990. Read and write. A VGA text screen with its font and its colours, as the ANSI editor of Artworx saves it.

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/artworx.c` and
  [FFmpeg](https://github.com/FFmpeg/FFmpeg) 8.0 (LGPL-2.1-or-later) `libavformat/bintext.c`.
- SAUCE: see [Binary Text](../BinaryText/SPEC.md#sauce).

## Layout

| Offset | Size | Content |
|---|---|---|
| 0 | 1 | version, 1 |
| 1 | 192 | the 64 colours of the VGA, red, green, blue, 0 to 63 each |
| 193 | 4096 | font: 256 characters of 8×16, a byte a row, highest bit left |
| 4289 | 160 a row | 80 cells a row: character, attribute |
| | | optional: `1A`, SAUCE |

There is no count of rows; it follows from the length.

## Colours

An attribute has the colour of the letter in its low four bits, that of the ground in its high four; nothing blinks. The 16
colours go through the registers the VGA starts with:

| Colour | 0–5 | 6 | 7 | 8–15 |
|---|---|---|---|---|
| Entry of the 64 | 0–5 | 20 | 7 | 56–63 |

A level `v` becomes `v << 2 | v >> 4`. The entries no colour uses keep what the VGA starts with: bits 5 to 0 of the index are
r g b R G B, a small letter adds 21, a capital 42. FFmpeg takes colour 6 from entry 6.

## Reading and writing here

- Entries 8 to 19 at their start values, behind the 1, are taken for a signature. Without them only the name decides.
- A last row that is not whole and levels above 63 are refused.
- Written files have a font and colours made for the picture: up to 256 different cells of two colours each and 16
  colours of 6 bits a channel come back as they were. Entry 6 is written like entry 20, so that FFmpeg shows the same.
