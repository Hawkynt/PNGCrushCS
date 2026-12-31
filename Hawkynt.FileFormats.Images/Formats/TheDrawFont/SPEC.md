# TheDraw font (`.tdf`)

Issue #1033. Read and write. Up to 34 fonts whose letters are drawn with characters of code page 437 on a text screen.

## Sources

- **Rung 1:** [tdfiglet](https://github.com/tat3r/tdfiglet) (BSD-3-Clause, notice in `tdfiglet.c`) and
  [retrofont](https://github.com/mkrueger/retrofont) (MIT or Apache-2.0).
- **Rung 4:** Roy/SAC, [TheDraw Fonts File (TDF) Specifications](http://www.roysac.com/blog/2014/04/thedraw-fonts-file-tdf-specifications/).

## Layout

`13`, `TheDraw FONTS file`, `1A`, then the fonts one after the other. Numbers have the lowest byte first.

| Offset | Size | Field |
|---:|---:|---|
| 0 | 4 | `55 AA 00 FF` |
| 4 | 1 | length of the name, at most 12 |
| 5 | 12 | name; what follows it has no meaning |
| 17 | 4 | not used, 0 but for one known file |
| 21 | 1 | type: 0 outline, 1 block, 2 colour |
| 22 | 1 | columns between two letters |
| 23 | 2 | size of the letters |
| 25 | 188 | for each character `!` to `~` where its letter starts, `FFFF` if it has none |
| 213 | | the letters |

Several characters may share a letter. Whatever follows the last font, such as a SAUCE record, is no font.

A letter is its width, its height, then its rows, and ends with `00` or with the letters:

| Bytes | Meaning |
|---|---|
| `0D` | next row |
| `26` before `0D` or `00` | in every type: end of a row below the base line, draws nothing |
| character | block and outline |
| character, attribute | colour; the attribute is that of a VGA, its highest bit blinks |

- A row may end early; what is missing is transparent.
- The height does not count rows with a `26` at their end, and the width not that sign, so the rows decide how large a letter is.
- `26` elsewhere is the character `&`. In a colour font `26 0D` could also be an `&` in light magenta; it is always the sign.

An outline font names the parts of a line, for which TheDraw puts characters of the style that is chosen. These are the
characters its editor shows, each part another one:

| Letter | A | B | C | D | E | F | G | H | I | J | K | L | M | N | O | @ |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Character | `CD` | `C4` | `B3` | `BA` | `D5` | `BB` | `D6` | `BF` | `C8` | `BE` | `C0` | `BD` | `B5` | `C7` | blank | blank |

## Reading here

- Every font is a frame: a sheet with 16 letters to a row, `!` first, down to the last character that has a letter. A cell is as
  large as the widest and the highest letter need, in characters of 8×16 of the VGA. Characters without a letter stay black.
- Block and outline fonts have no colour and are drawn light grey on black. Blinking letters stand still.
- A letter of more than 80 columns or 50 rows, a name longer than 12, a letter that starts outside, a character without its
  attribute, another type: refused as damaged.

## Checked

- The previews Roy/SAC shows of 48 collections, 9096 letters: 8902 are in them exactly as drawn here, colours included. The
  previews have the 8×16 font of another VGA card, so its 28 other shapes were compared by their colours only. Of the rest 147
  belong to `calvin` and `rowancap`, whose previews were made in another way, and 13 to `desertx` and `3d-fade`, which is
  not explained; 34 are fillers for missing characters, which the previews leave out.
- Blinking characters occur only in such fillers, so no preview shows how TheDraw draws them.

tdfiglet takes every `26` of a colour font for a character and retrofont every one for the sign. Both occur in real files, see
`dolcex.tdf` and `kevin1.tdf`.

## Writing here

A file that was read is written as it was, byte for byte. A picture becomes one font named `Sheet`:

- A letter has at most 30 columns and 12 rows, as in TheDraw. The picture is 16 letters wide with 1 to 5 rows of letters, or a single
  row of fewer. Six rows are a sheet only if the two cells behind `~` are black.
- Each cell gets a character and two colours, the ground one of the 8 dark ones, black where a character
  allows it: other programs take a blank for transparent whatever its ground. If all are light grey on black it is a block font.
- `00` and `0D` cannot be characters. Other programs leave out `01` to `1F` and `FF`; they are used only where they fit exactly.
