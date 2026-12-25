# Nintendo DS NITRO-System 2D graphics: NCGR, NCLR, NSCR, NCER

Issue #763. NCGR, NCLR, NSCR and NCER read and write.

## Provenance

- Rung 1, converted: NitroPaint (C, BSD-2-Clause) for the container, the four section layouts,
  the sheet-width guess, the screen panel order, the cell character addressing and the colour
  rounding; nitrogfx (C, MIT, in pret/pokediamond) for the LABL names and the inverted NCLR size.
  See `THIRD-PARTY-NOTICE.Nitro2D.txt`.
- Rung 4: GBATEK for the OAM attribute words and the BIOS LZ77 (type 0x10) stream; the
  ds-pokemon-hacking documentation for the section names.
- Oracles: [nitrogfx](https://github.com/red031000/nitrogfx) and the
  [NitroPaint](https://github.com/Garhoogin/NitroPaint) file readers and renderer.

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
| NCER `CEBK` | cell count (2), bank attributes (2, bit 0 bounding boxes), cell table offset (4), mapping (4: 0–3 1D 32–256 KiB, 4 2D), VRAM transfer offset, runtime string bank pointer, extended data offset |

Cells are 8 bytes (OBJ count, attributes, OBJ offset) or 16 with a bounding box (max X, max Y,
min X, min Y); each OBJ is three OAM words. Text screens wider or taller than 256 pixels store
their map in 32×32-tile panels.

### NCER cell bank writing

- The three OAM words and the cell and bank attribute words are preserved. OAM offsets start at
  the end of the cell table. The bank body starts with a 24-byte header. Its pointers are relative
  to the start of the body. Version and all five mapping values are selectable.
- Given a VRAM transfer table, write its maximum byte count and the offset to its entries
  relative to the table header. Each cell has one entry of two 32-bit words, source byte offset
  and byte count. Preserve both fields even when the source does not fall on a mapping boundary.
- Given a `UCAT` record, write its reversed magic, length (including its 8-byte header), 16-bit
  cell count, 16-bit attribute count per cell, and a 32-bit offset to its per-cell pointer table.
  The table contains one 32-bit offset per cell to that cell's array of 32-bit attributes. The
  table pointer and cell pointers are relative to the body of `UCAT`.
- `LABL` contains 32-bit offsets followed by NUL-terminated names. Offsets are relative to the
  beginning of the names. The first is zero. Names are exposed with a Latin-1 byte mapping so
  bytes in other encodings survive a rewrite. `UEXT` is an opaque user extension. nitrogfx
  includes a four-byte zero body when it writes labels. It writes the label section without
  alignment padding and can omit the final padding of a bank with only cells and OAM records.
- Both section-length conventions and the uncompressed, LZ10 and LZ11 forms can be written.
  The writer retains opaque runtime string-bank bytes and any CEBK extension data after UCAT.
- A file named `name.ncer.lz` is written with LZ10 through the image registry. Its companion
  paths are `name.ncgr` and `name.nclr`. Both wrapper types are detected by the unpacked header.
- Given a raster, partition its tile-aligned rectangle into legal hardware OBJs. Store one cell
  with that rectangle, and put the tile indices and palette beside it as NCGR and NCLR. Write the
  smallest 1D mapping boundary that can address all the OBJs with their required byte alignment.
  The input is limited to 512×256 and the DS limit of 128 OBJs per cell. Partial edge tiles are
  transparent. The same colour reduction and alpha threshold as NCGR apply.

## Behaviour

- Detected by magic and byte-order mark. NCER also checks the header inside an LZ wrapper.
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
  bounding box, mapping mode and label count matches nitrogfx's NCER → JSON. All 92 NCER cell
  banks also serialize byte for byte.
- For each of the five mapping modes, nitrogfx `c0da0555` generated a bank with bounds, VRAM
  transfers, user attributes and labels, and two banks without bounds, with and without padding.
  All 15 serialize byte for byte.
- NitroPaint `647df449` opened and rendered managed NCER, NCGR and NCLR sets with 4-bit and
  8-bit tiles. The 24×72, 40×32 and 504×248 rendered pictures all match byte for byte.
  nitrogfx's 4-bit rendering agrees within 1 per channel. Its 8-bit compositor doubles the
  character address, while NitroPaint and the DS use the mapping boundary in bytes.

## Unverified and left out

- Affine OBJ matrices live in the program, so affine OBJs are drawn unrotated. Raster authoring
  generates indexed sprite graphics in 1D mapping.
- A nonzero NCER runtime string bank pointer has no reference sample.
- Not read: NANR/NMAR animations, the NCL/NCG/NSC/ICG/ACG variants of NITRO-CHARACTER, Huffman and
  RLE compression, big-endian files.
