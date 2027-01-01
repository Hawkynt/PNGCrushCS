# TeX packed (`.pk`) and generic (`.gf`) fonts

Issue #1031. Read and write. Metafont draws a font for one printer and writes it as GF; `gftopk` packs it into PK, which TeX's
printer drivers and previewers read. Names usually state the resolution: `cmr10.600pk`. Such files are found by their first bytes.

## Sources

- **Rung 1:** `gftype.web` (David Fuchs) and `pktype.web` (Tomas Rokicki), both free of copyright. They hold the
  definition of the formats.
- Where the definition leaves a choice, the writers follow the output of `gftopk` and Metafont. No code of these was taken.

Numbers are stored most significant byte first. Numbers of four bytes have a sign, shorter ones have none unless marked `±`.

## Measures

| Measure | Unit |
|---|---|
| design size | points (1/72.27 inch) × 2^20 |
| resolution across, down | pixels per point × 2^16 |
| TFM width | design size × 2^-20 |
| advance across, up | pixels × 2^16 |

Codes that are the same modulo 256 share their measures. Columns are counted to the right, rows up; pixel 0, 0 stands on the
baseline right of the origin.

## PK

```mermaid
flowchart LR
  P["F7 59, note, measures"] --> S["commands for other programs"] --> G[glyph] --> S
  G --> E["F5, filled up with F6 to a multiple of 4"]
```

| Command | Followed by |
|---|---|
| 0 to 239 | a glyph; this is its flag byte |
| 240 to 243 | length (1 to 4 bytes), text for other programs |
| 244 | number (4) for other programs |
| 245 | the end; what stands behind it has no meaning |
| 246 | nothing |
| 247 | `59`, length of the note (1), note, design size (4), checksum (4), resolution across (4), down (4) |

The flag byte holds the packing (upper half), whether the first run is lit (8), and how long the fields are (lower three bits, `f`):

| `f` | Length | Code | TFM width | Advance | Width, height | Left, top |
|---|---|---|---|---|---|---|
| 0 to 3 | 1, and `f` × 2^8 | 1 | 3 | 1, whole pixels | 1, 1 | ±1, ±1 |
| 4 to 6 | 2, and (`f` - 4) × 2^16 | 1 | 3 | 2, whole pixels | 2, 2 | ±2, ±2 |
| 7 | 4 | 4 | 4 | 4 across, 4 up | 4, 4 | 4, 4 |

The length counts from behind the code. *Left* is how many columns the origin is right of the left edge, *top* the row number of
the top row.

**Packing 14:** the bits of all rows without a gap, filled up at the end.

**Packing `d` from 0 to 13:** runs of equal pixels in turn lit and dark, all rows in one, as half bytes:

| First half byte | Meaning |
|---|---|
| 0 | `z` zeros in all, then `z` + 1 digits: the number + (13 - `d`) × 16 + `d` - 15 |
| 1 to `d` | the number |
| `d` + 1 to 13 | with the next: (first - `d` - 1) × 16 + next + `d` + 1 |
| 14 | the number that follows says how often the row of the next run is repeated |
| 15 | that row is repeated once |

## GF

```mermaid
flowchart LR
  P["F7 83, note"] --> S["commands for other programs"] --> B[box] --> R["paint, skip, new row"] --> E[45] --> S
  E --> A["F8, measures of the font"] --> L["measures of each character"] --> Z["F9, place of F8, 83, DF × 4 to 7"]
```

| Command | Followed by, and meaning |
|---|---|
| 0 to 63 | paint that many pixels and change the colour |
| 64 to 66 | the same with a number of 1 to 3 bytes |
| 67 | a glyph: code, place of the one before with the same code modulo 256 or -1, lowest and highest column, lowest and highest row (4 each) |
| 68 | a glyph: code, width, highest column, height, highest row (1 each) |
| 69 | the end of the glyph |
| 70 | next row, starting dark |
| 71 to 73 | number (1 to 3): as many blank rows, then as 70 |
| 74 to 238 | next row, command - 74 dark pixels, then lit |
| 239 to 242 | length (1 to 4 bytes), text for other programs |
| 243 | number (4) for other programs |
| 244 | nothing |
| 245 | code (1), advance across, up, TFM width, place of the last glyph or -1 (4 each) |
| 246 | code (1), advance in whole pixels (1), TFM width, place (4 each) |
| 248 | place behind the last glyph, design size, checksum, resolution across, down, lowest and highest column, lowest and highest row (4 each) |

- A glyph starts dark in the highest row and the lowest column. The highest column is the one behind the last pixel.
- The box may be larger than what is painted. A few glyphs of Metafont have such boxes.

## Reading here

- The sheet has 16 glyphs to a row in stored order, white on black, each at its place in a cell all of them fit in.
- Commands for other programs are kept with the glyph they stand before, also those within a glyph of a GF font.
- A pixel painted outside the box of a GF glyph enlarges the box.
- Refused: files without an end, runs that do not fill their glyph exactly, glyphs of a GF font without measures, sheets of more
  than 1 MB and 1024 times the file.

## Writing here

- PK as `gftopk` writes it: the shortest packing, of equal ones the last; bits only where they are shorter. GF as Metafont does.
- A GF font becomes the PK font of `gftopk` with `TexPackedFontFile.FromGenericFont`, which takes the blank space around glyphs away.
- A picture is cut into cells as for a PSF font. The font is one for 10 points, its characters are numbered from 0. If no glyph
  reaches an edge of the cell, the first keeps its whole cell, so the sheet stays the same.

## Checked

| What | Against | Result |
|---|---|---|
| 99 GF fonts of 17 typefaces, 96 to 9600 dots to the inch | Metafont | written again byte for byte |
| the same as PK | `gftopk` | byte for byte |
| 161 PK fonts, 63 of them older or of other programs | `pktogf` | same pixels, measures and texts |
| the same, written again | the file | 155 byte for byte; 4 differ in the filling at the end, 2 were packed by another program |
| 36 pictures written as PK and GF | `pktype`, `gftype`, `pktogf`, `gftopk` | accepted, same pixels |
