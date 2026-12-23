# Half-Life sprite (`.spr`, IDSP version 2)

Issue #758. GoldSrc sprites (Half-Life, Counter-Strike, Xash3D): Quake's IDSP layout with a blend
mode and a palette of its own. Read and write. Every picture is one image, group members included.

## Provenance

Rung 2 (specification only, no code taken): Valve's `utils/sprgen/spritegn.h` and `sprgen.c` from the
Half-Life 1 SDK (Valve's SDK licence, which forbids use outside Half-Life mods) and Xash3D FWGS
`engine/client/cl_sprite.c` / `common/sprite.h` (GPL-3.0). The layout below was written from them;
nothing was copied or converted.

Oracle: sprgen from the same SDK, built locally on Linux, made the test sprite
`case.spr` (1218 bytes) from a hand-drawn LBM and a `.qc` script; its bytes are embedded in the
tests, and the writer reproduces them exactly. Xash3D's loader was read to confirm the meaning of
the blend modes.

## Layout (little-endian)

| Offset | Field | Notes |
| --- | --- | --- |
| 0 | `char[4] ident` | `IDSP` |
| 4 | `s32 version` | 2 (Quake sprites are 1 and are left to the Quake reader) |
| 8 | `s32 type` | 0 parallel upright, 1 facing upright, 2 parallel, 3 oriented, 4 parallel oriented |
| 12 | `s32 texFormat` | 0 normal, 1 additive, 2 index-alpha, 3 alpha-test |
| 16 | `f32 boundingradius` | |
| 20 | `s32 width`, `s32 height` | the largest picture |
| 28 | `s32 numframes` | frame entries, not pictures |
| 32 | `f32 beamlength` | |
| 36 | `s32 synctype` | 0 synchronised, 1 random |
| 40 | `s16 palette count` | 1 to 256 |
| 42 | `count × RGB` | |

Then `numframes` entries, each `s32 frametype`:

- 0 single: one picture.
- 1 group: `s32 count`, `count × f32` cumulative end times, `count` pictures.
- 2 angled (Xash3D): a group of exactly 8 pictures, one per viewing angle.

A picture is `s32 origin_x`, `s32 origin_y`, `s32 width`, `s32 height`, then `width × height`
palette indices, rows from the top. sprgen writes `origin_x = -(width >> 1)` and
`origin_y = height >> 1` unless the script sets an origin.

## Blend modes

- Normal and additive: opaque pictures through the palette (additive blending is a render matter).
- Index-alpha: every pixel has the colour of palette entry 255; the index is its opacity. Decoded
  as RGBA through a palette whose entries all carry entry 255's colour, with alpha = index.
- Alpha-test: index 255 is transparent.

## Writing

One single frame, laid out as sprgen does: type 2 (parallel), sync random, centred origin,
bounding radius `sqrt((w >> 1)² + (h >> 1)²)`, beam length 0, a 256-entry palette. A picture
with transparency becomes alpha-test with index 255 clear and up to 255 colours; anything else is
normal with up to 256.

## Refused

- Any version but 2, an unknown texFormat or frame type, a palette count of 0 or above 256.
- An angled group of other than 8 pictures; a group whose count or intervals do not fit the file.
- A picture with no area, or more pixels than the bytes left; more than 65536 pictures. Sizes are
  checked against the remaining data before anything is allocated.

## Unverified

- No retail Half-Life sprites were compared; only sprgen output and hand-built files.
- Angled groups follow Xash3D's reader; no file using them was available.
