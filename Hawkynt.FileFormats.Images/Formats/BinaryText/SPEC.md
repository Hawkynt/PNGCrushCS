# Binary Text (`.bin`)

Issue #994. Read and write. The memory of a VGA text screen: character, attribute, character, attribute, from the left and
from the top. No header, no font, no colours; SAUCE may follow.

## Sources

- **Rung 1:** [FFmpeg](https://github.com/FFmpeg/FFmpeg) 8.0 (LGPL-2.1-or-later) `libavformat/bintext.c`, `sauce.c`,
  `libavutil/xga_font_data.c`; [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/binary.c`,
  `drawchar.c`.
- **Rung 3:** [SAUCE 00.5](https://www.acid.org/info/sauce/sauce.htm).

## SAUCE

The last 128 bytes of a file. Before it may stand a comment block, before that the byte `1A`.

| Offset | Size | Content |
|---|---|---|
| 0 | 7 | `SAUCE00` |
| 7, 42, 62 | 35, 20, 20 | title, author, group; code page 437, filled with blanks |
| 82 | 8 | date, `YYYYMMDD` |
| 90 | 4 | `u32` length of the file without all this; often wrong |
| 94, 95 | 1, 1 | data type, file type |
| 96 | 4 × 2 | `u16` TInfo1 to TInfo4 |
| 104 | 1 | lines of comment |
| 105 | 1 | flags |
| 106 | 22 | name of the font, ends with 0 |

Comment block: `COMNT`, then 64 characters a line. Flags: bit 0 set, no blinking and 16 colours for the ground; bits 1 and 2:
1 is a cell of 8 dots, 2 one of 9; bits 3 and 4: the shape of the dots, not used here.

## Width

```mermaid
flowchart TD
  a{SAUCE, data type 5?} -- file type 2 to 255 --> b[twice the file type]
  a -- file type 1 --> c[twice TInfo1, or 2 if it is 0]
  a -- "no, or file type 0" --> d{whole rows of 160?}
  d -- yes --> e[160]
  d -- no, but of 80 --> f[80]
```

The width a SAUCE of another data type names is not used: files that say 80 there are 160 wide. If the bytes up to `1A` are
not whole rows, the length SAUCE states is tried. One byte too many is left out.

## Picture

- Colours: the 16 of the EGA. Low four bits of an attribute: letter. Bits 4 to 6: ground. Bit 7: blinking, or bright ground if
  SAUCE says so. Blinking letters are drawn lit.
- Font: `IBM VGA` 8×16 with the shapes the VGA has for cells of 9 dots; `IBM VGA50` and `IBM EGA43` 8×8; `IBM EGA` 8×14;
  each also with ` 437` behind it. No name: `IBM VGA`. Other fonts of the SAUCE list are refused by name.
- In a cell of 9 dots the ninth repeats the eighth for characters C0 to DF, and is ground for the others.

## Reading and writing here

- Without SAUCE nothing says that a `.bin` is text. It is read only if at least two of five attributes are the same as the one
  before, at most half of the cells repeat one byte, and it is no BMP.
- FFmpeg takes bit 7 always for a bright ground, and draws cells of 8 dots only. libansilove's tool takes the width from TInfo1.
- Written files have SAUCE with the width, flags 3 and `IBM VGA`. A picture becomes the characters and colours nearest to it; one
  that this format drew comes back as it was. Its width is an even number of cells, 510 at most.
