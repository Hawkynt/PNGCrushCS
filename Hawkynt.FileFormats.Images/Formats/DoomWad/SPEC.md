# Doom WAD (`.wad`, IWAD/PWAD)

Issue #754 (with `DoomPicture`). The lump archive of id Tech 1 games, read as the graphics it holds.
Read and write; every lump is kept, so a WAD written back still has its levels, sounds and music.

## Provenance

Rung 2 (specification only): the Doom Wiki pages "WAD", "Flat", "PLAYPAL" and id's released Doom
source (`w_wad.c`, `r_data.c`; GPL-2.0). Lump detection follows the markers the engines use. No code
was copied. Rung 4: the Unofficial Doom Specs v1.666 ([8-2] COLORMAP, [8-4] TEXTURE1/2, [8-5]
PNAMES) and the ZDoom wiki pages "TEXTURE1 and TEXTURE2" (Strife's layout), "COLORMAP" and
"STARTUP" (Hexen's planar start-up screen). Oracle: DeuTex 5.2.3 run locally on Freedoom 0.13.0 (`freedoom2.wad`,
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
  64000-byte lump as a raw 320x200 screen (Heretic, Hexen and Strife title, help and credit pages,
  Strife's `STARTUP0`), a 50560-byte `AUTOPAGE` as Heretic's and Hexen's 320x158 automap
  background, or a 153648-byte `STARTUP` as Hexen's start-up screen: 16 colours of three 6-bit
  values, then four planes of 640x480 bits, plane n bit n of the colour, the leftmost pixel in a
  byte's top bit. Its colours are widened as `v << 2 | v >> 4`.
- Never graphics, by name: PLAYPAL, COLORMAP, ENDOOM and its kin, TEXTURE1/2, PNAMES, GENMIDI,
  DMXGUS(C), TINTTAB, FOGMAP, XLATAB and the level lumps (THINGS, LINEDEFS, ... BEHAVIOR, TEXTMAP,
  ZNODES, DIALOGUE, ENDMAP and others).

After those, in this order:

- Composite textures, every entry of every `TEXTURE1`/`TEXTURE2`: `s32 count`, `count` offsets, at
  each `char[8] name`, `u32 flags`, `s16 width`, `s16 height`, a `u32` column directory (Doom only),
  `s16 patch count`, then per patch `s16 x`, `s16 y`, `s16 PNAMES number` and (Doom only) two unused
  `s16`. The layout (Doom's 22/10 or Strife's 18/6 bytes) under which more entries end where the next
  begins is taken. `PNAMES` is `s32 count` and 8-byte names; a name means the WAD's last lump of that
  name, as the engine looks lumps up. Patches are drawn in order, each over the earlier ones and
  clipped to the texture; texels no patch covers stay transparent. Missing or unreadable patches
  are left out. Entries larger than 4096 either way, or running past their lump, are skipped.
- `PLAYPAL`: every palette of it as one row of 256 RGB pixels (14 rows in Doom).
- `COLORMAP` and Hexen's `FOGMAP`: one row of 256 indices per light level (34 in Doom), drawn
  through the palette, so a row shows the colour each index becomes at that level.

Graphics come before tables, so a WAD's first image stays a graphic. All indexed images are drawn
through the WAD's first PLAYPAL palette, or Doom's when it has none (a PWAD usually); the start-up
screen has its own.

## Writing

Header, lump data in directory order, directory at the end; empty lumps point at the directory.
From a picture: a PWAD with one lump, `IMAGE`, holding a Doom picture in Doom's palette.

## Refused

- Anything but `IWAD`/`PWAD` (Quake's `WAD2` and Half-Life's `WAD3` have their own readers).
- A directory or lump outside the file; a negative count or size.
- Lumps sharing data so often that copying them would exceed eight times the file or 512 MiB.

## Verification

- DeuTex on Freedoom (above) for pictures, flats and raw screens.
- The Hexen 1.1 shareware demo `HEXEN.WAD` (local only, never committed): `STARTUP` draws as the
  start-up screen, `AUTOPAGE` as the automap parchment, `COLORMAP`/`FOGMAP` and the 28 `PLAYPAL`
  palettes as tables, and its TEXTURE1 textures assemble into seamless walls — checked by looking at
  them; no tool here renders Hexen's start-up screen or assembles textures to compare against.
- Freedoom's TEXTURE1/2 compose without missing patches.

## Not covered

- Strife's `STRT*` start-up sprites, Hexen's start-up progress lumps (`NOTCH`, `NETNOTCH`), the
  alpha and beta versions' other graphic forms, and the `TINTTAB`/`XLATAB` translucency tables.
- Pictures are not drawn at a COLORMAP light level nor through PLAYPAL's tint palettes; the tables
  are shown as they are.
- Textures follow the clipped, layered composition of later ports, not vanilla's single-patch column
  quirks (tutti-frutti, the Medusa effect).
