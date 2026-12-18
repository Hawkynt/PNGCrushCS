# Nintendo DS NITRO-System 2D graphics: NCGR, NCLR, NSCR, NCER

Issue #763. NCGR, NCLR and NSCR read and write; NCER read only.

## Provenance

- Rung 1, converted: NitroPaint (C, BSD-2-Clause) for the container, the four section layouts,
  the sheet-width guess, the screen panel order, the cell character addressing and the colour
  rounding; nitrogfx (C, MIT, in pret/pokediamond) for the LABL names and the inverted NCLR size.
  See `THIRD-PARTY-NOTICE.Nitro2D.txt`.
- Rung 4: GBATEK for the OAM attribute words and the BIOS LZ77 (type 0x10) stream; the
  ds-pokemon-hacking documentation for the section names.
- Oracle: nitrogfx, built and run locally.

## Container

Every file: a 16-byte header — the magic written back to front (`RGCN`, `RLCN`, `RCSN`, `RECN`),
byte-order mark `FF FE` (little-endian only), version, file length, header length (0x10), section
count — then sections of a reversed four-character name and a length that includes its 8-byte
header. Files of the early G2D runtime leave the 8 bytes out of the section lengths; they are
recognised by their file length, as NitroPaint does. A file whose first byte is 0x10 (LZ10) or 0x11
(LZ11) and whose unpacked bytes carry the magic is unpacked first (at most 16 MiB).

| Section | Body |
| --- | --- |
| NCLR `PLTT` | depth code (3 = 4-bit, 4 = 8-bit), extended-palette flag, colour length, colour offset (0x10), BGR555 colours |
| NCLR `PCMP` | palette count, 0xBEEF, table offset (8), one palette number per stored palette |
| NCGR `CHAR` | tiles high (2), tiles wide (2), depth code (4), OBJ mapping (4), character format (bit 0 bitmap, bit 8 VRAM transfer), data length, data offset (0x18) |
| NSCR `SCRN` | width and height in pixels (2 each), colour mode (2), screen format (2: text, affine, extended affine), map length (4), map |
| NCER `CEBK` | cell count (2), bank attributes (2, bit 0 bounding boxes), cell table offset (4), mapping (4: 0–3 1D 32–256 KiB, 4 2D), VRAM transfer offset, padding, extended data offset |

Cells are 8 bytes (OBJ count, attributes, OBJ offset) or 16 with a bounding box (max X, max Y,
min X, min Y); each OBJ is three OAM words. Text screens wider or taller than 256 pixels store
their map in 32×32-tile panels.

## Behaviour

- Detected by magic and byte-order mark; LZ-compressed files by extension.
- Colours: five-bit channels are widened with rounding (`(v * 255 + 15) / 31`, NitroPaint's table)
  and narrowed to nearest. Index 0 is transparent, as the DS draws it.
- NCGR: under 2D mapping the stored sheet size is used when it covers the tiles exactly; otherwise
  (1D mapping, or 0xFFFF sizes) the width is guessed as NitroPaint does — 32 tiles when the count is
  a multiple of 32, else the wider side of the squarest factor pair. Bitmap graphics are cut into
  tiles. Without a `.nclr` beside it the indices are drawn as a grey ramp.
- NCLR: drawn as a swatch, 16 colours a row; a picture written as NCLR becomes its pixels as colours
  (at most 4096). A PCMP palette is laid out at its palette numbers. Some files store 0x200 minus
  the colour length, or (compressed palettes from the G2D converter) the length of the palettes left
  out; the section length is used and the field is written back as it was.
- NSCR: drawn with the `.ncgr` and `.nclr` of the same name; without characters each tile is a flat
  grey of its tile number's low byte. Extended palettes (colour mode 2) pick 256-colour palettes.
- NCER: one picture per cell, drawn inside the rectangle its OBJs cover, the first OBJ on top.
  Character names are scaled from mapping-boundary units to tiles as NitroPaint does; VRAM-transfer
  banks add each cell's transfer source. Without characters each OBJ is an opaque rectangle.
- Writing: a picture becomes 4-bit when 15 colours plus transparency suffice, else 8-bit (median cut
  beyond 255 colours); pixels under half opacity become index 0. NCGR is written 2D-mapped with its
  `.nclr`; NSCR is written as a text screen with its `.ncgr` and `.nclr`, identical, mirrored and
  flipped tiles stored once (at most 1024 distinct tiles).
- Refused before allocating: unknown depth codes, sections shorter than their headers, data running
  past its section, screens with fewer map entries than tiles, cells or OBJs outside the bank, LZ
  streams that claim more than they could hold.

## Verification

- nitrogfx converted a 16-colour and a 256-colour PNG to NCGR/NCLR (and LZ10 NCGR): this package
  decodes the same pixels as nitrogfx's own NCGR → PNG within 1 per channel (nitrogfx truncates where
  NitroPaint rounds) and writes both files back byte for byte.
- Real files (pret/pokediamond `files/application/custom_ball`, kept locally, not committed): all 98
  NCGRs decode as nitrogfx renders them with an NCLR of the set (within 1); all 9 NCLRs and 4 NSCRs
  and all 98 NCGRs are written back byte for byte; for all 92 NCERs every cell, OBJ attribute,
  bounding box, mapping mode and label count matches nitrogfx's NCER → JSON.

## Unverified and left out

- NSCR and NCER drawing has no oracle that runs here (NitroPaint is Windows-only); it follows
  NitroPaint's code. Affine OBJ matrices live in the program, so affine OBJs are drawn unrotated.
- NCER is read-only: writing cells needs a layout decision for OBJ packing that no oracle covers.
- Not read: NANR/NMAR animations, the NCL/NCG/NSC/ICG/ACG variants of NITRO-CHARACTER, Huffman and
  RLE compression, big-endian files.
