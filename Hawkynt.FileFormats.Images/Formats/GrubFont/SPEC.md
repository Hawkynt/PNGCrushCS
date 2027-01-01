# GRUB 2 font, PFF2 (`.pf2`)

Issue #1012. Read and write. The bitmap font of the boot loader GRUB 2; `grub-mkfont` makes it from other fonts.

## Sources

- **Rung 1:** `unix/pff2.py` of monobit and `modules/pff2.c` of Deark (both MIT), the Kaitai Struct description `grub2_font.ksy`
  (CC0).
- The chapter *PFF2 Font File Format* of the GNU GRUB developer manual.

## File

```mermaid
flowchart LR
  F["FILE, 4, PFF2"] --> S["NAME, FAMI, WEIG, SLAN, PTSZ, MAXW, MAXH, ASCE, DESC"] --> C["CHIX: index of the characters"] --> D["DATA: glyphs to the end of the file"]
```

Numbers are stored most significant byte first. A section is four letters, the length of its contents (4) and the contents.

| Section | Contents |
|---|---|
| `FILE` | `PFF2` |
| `NAME`, `FAMI` | name of the font, name of its family; texts end in a zero byte |
| `WEIG`, `SLAN` | `normal` or `bold`, `normal` or `italic` |
| `PTSZ` | size in points (2) |
| `MAXW`, `MAXH` | width of the widest, height of the highest glyph (2) |
| `ASCE`, `DESC` | rows above and below the baseline (2) |
| `CHIX` | 9 bytes for each character: character (4), flags (1), place of the glyph from the start of the file (4) |
| `DATA` | the glyphs; the length is FFFFFFFF |

A character is its code point. In Arabic and Syriac the top bits state the form of the letter: 80000000 where it is joined to the
letter at its right, 40000000 to the one at its left. Both were derived from fonts of `grub-mkfont`: only letters that join on both
sides have the second. Characters are sorted by this number, as GRUB searches them by halves. The lower three bits of the flags state a compression. None
was ever defined, so they are 0.

| Glyph | Size |
|---|---|
| width, height | 2, 2 |
| left edge from the origin, lower edge from the baseline | ±2, ±2 |
| advance | ±2 |
| pixels | width × height bits without gaps between the rows, filled up to a byte |

## Reading here

- The sheet has 16 glyphs to a row in the order of the index, white on black, each at its place in a cell all of them fit in.
- Sections of other names are kept.
- Refused: characters that are not in Unicode, compressed glyphs, a section that is there twice, glyphs outside `DATA` or longer together than it, sheets of more than
  16 MB and 256 times the file.

## Writing here

- Sections in the order above, sections of other names in front of `CHIX`. Characters are sorted, and none may be there twice.
- `MAXW` and `MAXH` are worked out from the glyphs.
- A picture is cut into cells as for a PSF font, and the blank space around each glyph is taken away. If no glyph reaches an edge of
  the cell, the first keeps its whole cell, so the sheet stays the same. The glyphs stand on the baseline and are numbered from 0,
  without the surrogates D800 to DFFF.

## Checked

| What | Against | Result |
|---|---|---|
| 14 fonts of `grub-mkfont` (DejaVu Sans, Terminus, Unifont, Minecraft), 218788 glyphs | monobit | same characters, boxes, advances and pixels; joining apart, which monobit does not know |
| the same, written again | the files | byte for byte |
| 42 pictures written as fonts | monobit | same sheet |
| the same | Deark | read, but for 3 with glyphs 1000 pixels high, which Deark refuses |
