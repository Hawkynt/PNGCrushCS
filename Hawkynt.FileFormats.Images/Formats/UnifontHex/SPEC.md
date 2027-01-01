# GNU Unifont HEX (`.hex`)

Issue #1010. Read and write. The text GNU Unifont is drawn in: one glyph to a line, sixteen rows high.

## Sources

- **Rung 1:** `modules/unifont.c` of Deark and `text/hex.py` of monobit (both MIT).
- The builds of Unifont 18.0.02, which state what the font itself uses.

## Lines

| Line | Meaning |
|---|---|
| `0041:0000000018242442427E424242420000` | code point in 4 to 6 hexadecimal digits, a colon, the rows from top to bottom |
| `# text` | a comment |
| empty | nothing |

| Digits behind the colon | Glyph |
|---|---|
| 32 | 8x16 |
| 64 | 16x16 |
| 96 | 24x16 |
| 128 | 32x16 |
| 16 to 62, even | 8 pixels wide, two digits to a row: 8x8 to 8x31, the extended form of PC-BASIC |

The leftmost pixel is the top bit, and a set bit is ink.

## Reading here

- The sheet has 16 glyphs to a row in the order of the file, white on black. A cell is as wide as the widest glyph; narrower ones
  stand at its left.
- Digits may be capital or small, lines may end in LF or CR LF, blanks at the end of a line count for nothing.
- Refused: any other line, glyphs of different heights in one file, code points beyond 10FFFF, files without a glyph.
- monobit reads 96 and 128 digits as 16 pixels wide. Here they are 24 and 32 wide, as in Deark and in Unifont, where every glyph
  has 16 rows.
- monobit's lines for several code points (`0041,0301:`) are its own and refused.
- `.hex` is mostly Intel's format for the contents of memory chips, so the first glyph has to be there as well.

## Writing here

- Capital digits, 6 for a code point beyond FFFF, otherwise as many as were read and 4 in a new font, lines ending in LF. Comments and empty lines stay where they were.
- A picture is cut into cells 16 rows high and 8, 16, 24 or 32 wide: a sixteenth of its width, or in a picture of a single row the
  smallest that leaves at most 16 glyphs. Pictures of other sizes are refused.
- Each glyph is written in the smallest width that holds it. If none needs the whole cell, the first keeps it, so the sheet stays
  the same.
- The glyphs are numbered from 0, without the surrogates D800 to DFFF.

## Checked

| What | Against | Result |
|---|---|---|
| the 7 builds of Unifont 18.0.02 and a font 8 pixels wide, 448198 glyphs | monobit | same code points, sizes and pixels |
| the same, written again | the files | byte for byte |
| 18 pictures written as fonts with glyphs up to 16 pixels wide | monobit | same sheet |
| a picture each for 8, 16, 24 and 32 pixels | Deark | every glyph with the same pixels |
