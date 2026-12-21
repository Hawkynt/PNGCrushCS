# Doom WAD (`.wad`, IWAD/PWAD)

Issue #754 (with `DoomPicture`). The lump archive of id Tech 1 games, read as the graphics it holds.
Read and write; every lump is kept, so a WAD written back still has its levels, sounds and music.

## Provenance

Rung 2 (specification only): the Doom Wiki pages "WAD", "Flat", "PLAYPAL" and id's released Doom
source (`w_wad.c`, `r_data.c`; GPL-2.0). Lump detection follows the markers the engines use. No code
was copied. Oracle: DeuTex 5.2.3 run locally on Freedoom 0.13.0 (`freedoom2.wad`,
BSD-3-Clause; kept locally); of the 2975 graphics of `freedoom2.wad` (pictures and flats) 2974
match DeuTex's extraction. The other, the flat DUMMY2, is all index 247, which DeuTex shows as its
transparent colour.

## Layout (little-endian)

| Offset | Field |
| --- | --- |
| 0 | `IWAD` or `PWAD` |
| 4 | `s32 lump count` |
| 8 | `s32 directory offset` |

The directory is `count` entries of `s32 position`, `s32 size`, `char[8] name` (NUL-padded).
Lumps may share data; markers have size 0.

## Graphics

In directory order:

- Between `F_START`/`F_END` (or `FF_START`/`FF_END`; nested `F1_START`... are plain markers):
  flats, raw rows of 4096 (64x64) bytes, or 8192 (64x128), 16384 (128x128), 65536 (256x256) in
  later ports. Other sizes there are skipped.
- Elsewhere: every lump that passes the Doom picture check (see `DoomPicture/SPEC.md`), else a
  64000-byte lump as a raw 320x200 screen (Heretic, Hexen and Strife title, help and credit pages).
- Never graphics, by name: PLAYPAL, COLORMAP, ENDOOM and its kin, TEXTURE1/2, PNAMES, GENMIDI,
  DMXGUS(C), TINTTAB, FOGMAP, XLATAB and the level lumps (THINGS, LINEDEFS, ... BEHAVIOR, TEXTMAP,
  ZNODES, DIALOGUE, ENDMAP and others).

All are drawn through the WAD's first PLAYPAL palette, or Doom's when it has none (a PWAD usually).

## Writing

Header, lump data in directory order, directory at the end; empty lumps point at the directory.
From a picture: a PWAD with one lump, `IMAGE`, holding a Doom picture in Doom's palette.

## Refused

- Anything but `IWAD`/`PWAD` (Quake's `WAD2` and Half-Life's `WAD3` have their own readers).
- A directory or lump outside the file; a negative count or size.
- Lumps sharing data so often that copying them would exceed eight times the file or 512 MiB.

## Not covered

- Hexen's `STARTUP` (640x480, 4-bit planar with its own 16 colours) and Heretic's 320x158
  `AUTOPAGE`-sized lumps; Strife's and the alpha versions' other graphic forms.
- TEXTURE1/2 composite textures are not assembled; the patches they use are read one by one.
- COLORMAP light levels and the 13 tint palettes after the first in PLAYPAL are not applied.
