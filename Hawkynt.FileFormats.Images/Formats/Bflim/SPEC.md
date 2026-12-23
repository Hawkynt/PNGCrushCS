# BFLIM — NintendoWare layout image (3DS and Wii U)

## Layout

Texel data first, then a 0x28-byte footer ending the file. The byte-order mark decides the
flavour: bytes FF FE (little-endian) are 3DS files, FE FF (big-endian) Wii U files.

| Offset | Size | Field |
|--------|------|-------|
| 0x00 | 4 | `FLIM` |
| 0x04 | 2 | byte-order mark |
| 0x06 | 2 | header size, 0x14 |
| 0x08 | 4 | version (Wii U 0x02020000 / 0x03030000, 3DS e.g. 0x07020100) |
| 0x0C | 4 | file size |
| 0x10 | 2 | section count, 1 |
| 0x12 | 2 | reserved |
| 0x14 | 4 | `imag` |
| 0x18 | 4 | section size, 0x10 |
| 0x1C | 2 | width |
| 0x1E | 2 | height |
| 0x20 | 2 | alignment |
| 0x22 | 1 | format |
| 0x23 | 1 | Wii U: tile mode (bits 0-4), swizzle (bits 5-7). 3DS: orientation |
| 0x24 | 4 | image size |

### 3DS

Format numbers and texels as BCLIM (see ../Bclim/SPEC.md and ../PicaTexture/SPEC.md), stored at
power-of-two sides of at least 8.

### Wii U

A single-level GX2 surface of the visible size; tile mode 1..16 and swizzle word
`(bits 5-7) << 8` (see ../Gx2/SPEC.md). Format numbers, with the GX2 format and component
selectors used:

| # | Meaning | GX2 | selectors |
|---|---------|-----|-----------|
| 0 | L8 | R8 | R R R 1 |
| 1 | A8 | R8 | 1 1 1 R |
| 2 | LA4 | R4G4 | R R R G |
| 3 | LA8 | R8G8 | R R R G |
| 4 | HILO8 | R8G8 | R G 0 1 |
| 5 | RGB565 | R5G6B5 | R G B 1 |
| 7 | RGB5A1 | R5G5B5A1 | R G B A |
| 8 | RGBA4 | R4G4B4A4 | R G B A |
| 9 | RGBA8 | R8G8B8A8 | R G B A |
| 12-14 | BC1-BC3 | BC1-BC3 | R G B A |
| 15 | BC4 (luminance) | BC4 | R R R 1 |
| 16 | BC4 (alpha) | BC4 | 1 1 1 R |
| 17 | BC5 (luminance, alpha) | BC5 | R R R G |
| 20 | RGBA8 sRGB | R8G8B8A8 sRGB | R G B A |
| 21-23 | BC1-BC3 sRGB | BC1-BC3 sRGB | R G B A |
| 24 | RGB10A2 | R10G10B10A2 | R G B A |

## Writing

Read files of either flavour are written back byte for byte. Pictures are encoded as 3DS files
only (RGBA8 or RGB8, or any uncompressed PICA format on request): a Wii U encoder would need BC
encoders and a tile mode/swizzle choice, which this change does not add.

## Refused

Unknown format numbers (6, 10, 11, 18, 19, above 24 on the Wii U); Wii U tile mode 0; 3DS files
with a non-zero orientation byte ("orientation flag ... not supported": 3DSkit swaps width and
height for values 4 and 8 in version 7.2.1.0, other tools disagree on the meaning); sides
outside 1..1024 (3DS) or 1..8192 (Wii U); data shorter than the surface needs.

## Sources

* Kinnay's NintendoWare wiki "BFLIM" (rung 4): footer layout, Wii U format table.
* BFLIM Extractor 2.3 by AboodXD (GPL-3.0, rung 2): format-to-GX2 mapping and swizzle bits as
  facts, used as an oracle; nothing copied.
* 3DSkit by Tyulis (GPL-3.0, rung 2): 3DS numbering and the orientation byte, facts only.
* Oracle: BFLIM Extractor wrote Wii U files from DDS files of a synthetic 40x24 gradient (RGBA8
  in tile mode 4 with swizzle 6 and in mode 1, BC1 in its default mode, BC3 in mode 2). Our
  decode gives the source pixels / DDS blocks exactly. 3DS files are checked against the
  bclimtool vectors (same texels behind a FLIM footer).

## Unverified

No real game files were available. Selectors for formats 2, 3, 4, 15-17 follow the wiki's
component names; BFLIM Extractor does not decode HILO8 at all.
