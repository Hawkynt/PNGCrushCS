# NSBTX — Nintendo DS NitroSystem texture archive (BTX0)

## Layout (little-endian)

Container header, 0x10 bytes: `BTX0`, byte-order mark 0xFEFF (bytes FF FE), version u16 (1),
file size, header size u16 (0x10), section count u16, then one u32 offset per section. The
first section starting with `TEX0` is the texture block; other sections are ignored.

TEX0 header (offsets inside the block):

| Offset | Size | Field |
|--------|------|-------|
| 0x00 | 4 | `TEX0` |
| 0x04 | 4 | block size |
| 0x0C | 2 | texture data size / 8 |
| 0x0E | 2 | texture dictionary offset |
| 0x14 | 4 | texture data offset |
| 0x1C | 2 | 4x4-compressed texel data size / 8 |
| 0x1E | 2 | dictionary offset again |
| 0x24 | 4 | 4x4 texel data offset |
| 0x28 | 4 | 4x4 palette-slot data offset (half the texel data's size) |
| 0x30 | 4 | palette data size / 8 |
| 0x34 | 4 | palette dictionary offset |
| 0x38 | 4 | palette data offset |

A dictionary ("info block"): dummy byte 0, entry count, size u16; a lookup block (header size 8,
size, constant 0x17F, one u32 per entry — the SDK's name search tree, written as zero here);
a data block (entry size, size, entries); 16-byte NUL-padded names. Texture entries are two
words: the texture parameter word and one more word kept as stored. Palette entries are two
half-words: offset / 8 and a flag word (bit 0 set for 4-colour palettes), kept as stored.

Texture parameter word: bits 0-15 texel offset / 8, 16-19 repeat/flip, 20-22 width 8 << n,
23-25 height 8 << n, 26-28 format, 29 colour 0 transparent, 30-31 coordinate transform.

## Texel formats

| # | Format | Texel |
|---|--------|-------|
| 1 | A3I5 | index bits 0-4, alpha bits 5-7 widened to 5 bits as (a << 2) \| (a >> 1) |
| 2 | 4 colours | 2-bit indices, low bits first |
| 3 | 16 colours | 4-bit indices, low nibble first |
| 4 | 256 colours | 8-bit index |
| 5 | 4x4 compressed | 32-bit word of 2-bit indices per 4x4 block, row by row; a u16 slot per block: colour pair (bits 0-13) and mode (14-15) — mode 0: c0 c1 c2 transparent, 1: c0 c1 (c0+c1)/2 transparent, 2: c0 c1 c2 c3, 3: c0 c1 (5c0+3c1)/8 (3c0+5c1)/8 |
| 6 | A5I3 | index bits 0-2, alpha bits 3-7 |
| 7 | direct | BGR555 with alpha in bit 15 |

Colours are BGR555 little-endian; 5-bit values widen by bit replication. For the palette formats
index 0 is transparent when bit 29 is set. Colours read past the palette data are black, as
apicula reads them.

## Mapping

Each texture is one image (multi-image). The file does not say which palette belongs to a
texture: `FindPalette` takes the only palette, else one named like the texture, then with "_pl",
"_p" or "_" appended (apicula uses the first two, xoreos-tools all four). `ToRawImage(file,
texture, palette)` decodes with any palette.

## Writing

Read files are written back byte for byte when they come from this writer; files from other
tools are rewritten in this layout (lookup-tree words become zero). Pictures (sides 8 << n up to
1024) are encoded losslessly where possible after BGR555 reduction: 4/16/256 colours with
colour 0 transparent if needed, A5I3 or A3I5 for translucent pictures whose colours fit, direct
colour otherwise (1-bit alpha). 4x4 compression is never produced.

## Refused

Files without a BTX0 container and TEX0 block, dictionaries or texel data outside the block,
dictionary entries of the wrong size, sides beyond 1024, format 0 at decode time, a palette
texture with no palette to pair with.

## Overlap with NdsTexture

`Formats/NdsTexture` reads headerless 4-bit tile dumps (`.nbfs`); it shares nothing with this
container, so no code is reused and extensions do not clash.

## Sources

* apicula by scurest, 0BSD (rung 1): TEX0 and dictionary layout, parameter bits, all decoders,
  palette pairing — converted, see THIRD-PARTY-NOTICE.Nsbtx.txt.
* GBATEK (rung 3/4): DS texture formats and the 4x4 compression modes, cross-check.
* xoreos-tools nsbtxfile.cpp (GPL-3.0, rung 2): the extra "_p" and "_" palette name suffixes.
* Oracle: apicula (built from commit 3d4e91e) dumps the textures of a synthetic file in all seven
  formats that this writer produced; the SHA-256 of its PNG pixels are the test vectors.

## Unverified

No real game files were available; the texture entry's second word is kept but not interpreted.
