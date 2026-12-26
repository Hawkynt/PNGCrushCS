# Doom picture (`.lmp`)

Issue #754 (with `DoomWad`). The column format of id Tech 1 (Doom, Heretic, Hexen, Strife and their
ports) for wall patches, sprites, menu and status-bar graphics. Read and write. One image a file.

## Provenance

Rung 2 (specification only, no code taken): the Doom Wiki "Picture format" page, id's released Doom
source (`r_data.c`, `r_things.c`, `v_video.c`; GPL-2.0), DeuTex 5.2.3 `src/picture.c` (GPL-2.0) and
ZDoom's tall-picture rule as documented on the Doom Wiki. The layout below was written from them.

Rung 1 data: the default palette is Freedoom 0.13.0's PLAYPAL (BSD-3-Clause), copied exactly into
`DoomPlaypal.cs`; see `THIRD-PARTY-NOTICE.DoomPicture.txt`. Freedoom keeps Doom's palette: its
lump is byte-identical to the PLAYPAL of id's `doom2.wad`. The flat format (`DoomFlat`) draws with
the same table (#1929).

Oracle: DeuTex 5.2.3, built locally. It built the test PWAD (a tall 3x300 and a small 5x4 sprite
from hand-made PPMs; synthetic, embedded in the tests) and extracted all 2735 pictures of Freedoom
0.13.0's `freedoom2.wad` (graphics, patches, sprites) to PPM; this reader's output was compared
with them locally. Pictures from this writer were extracted by DeuTex the same way.

## Layout (little-endian)

| Offset | Field |
| --- | --- |
| 0 | `s16 width`, `s16 height` |
| 4 | `s16 leftoffset`, `s16 topoffset` (drawing origin; sprites hang from it) |
| 8 | `width × u32` column offsets from the start of the lump |

A column is a list of posts ending with a `0xFF` byte. A post is `u8 topdelta`, `u8 length`, one
unused byte, `length` palette indices, one unused byte. Rows no post covers are transparent.
Columns may share their data.

Tall pictures (DeePsea, ZDoom, DeuTex): a `topdelta` not greater than the previous post's top is
added to it rather than taken as a row. Writers start a tall run with an empty post at 254, then
give each post's distance from the previous one, inserting further empty posts of delta 254 when a
gap is longer. Vanilla Doom cannot draw rows past 254 at all.

## Palette

Pictures carry none. Reading from a file uses a `PLAYPAL` lump beside it (`PLAYPAL.lmp`,
`PLAYPAL`, `playpal.pal` in either case; its first 768 bytes), otherwise Doom's palette. COLORMAP
(light levels) does not change the picture's colours and is not used.

## Decoding

Indexed8 when every pixel is covered; RGBA through the palette with the gaps transparent otherwise.

## Writing

Columns of runs of opaque pixels, at most 255 a post; rows from 254 on in the tall form above;
identical columns stored once; the unused bytes repeat the first and last pixel, as id's tools did.
From a picture: every colour maps to the nearest of Doom's palette (the games only have that one),
pixels less than half opaque become gaps, offsets are zero.

## Detection

No signature. Under `.lmp` (shared with Quake's picture lumps) a file is a Doom picture when the
size is positive, the column table fits, every column offset lies after the table and every
column's posts end with `0xFF` inside the file. A Quake lump never passes: its 32-bit width puts a
zero in the height field.

## Refused

- Sizes below 1, a column table or a post running past the end, a column offset into the header or
  the table.
- More than 2^26 pixels, refused before allocating.

## Unverified

- The Alpha/beta formats DeuTex knows (byte-sized offsets, no pad bytes) are not read.
- Posts that start at row 254 with pixels in a picture of 255 rows or more: vanilla Doom and ZDoom
  draw them at 254 (as here), DeuTex takes 254 as the tall marker. None were seen.
