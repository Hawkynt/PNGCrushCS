# LithTech DTX texture

Issue #760. Textures of the LithTech engine (Shogo, Blood 2, No One Lives Forever and others),
`.dtx`. Read and write. Cube maps expose their six faces as images.

## Provenance

Rung 1: [godot-dtx-reader](https://github.com/haekb/godot-dtx-reader) (MIT) as the reference for the
header and palettes, rewritten in C#. Rung 2: the published LithTech engine headers were used as a
specification only (not copied) for the 32-bit byte order and the meaning of a stored format byte
of 0. See THIRD-PARTY-NOTICE.LithTechDtx.txt.

## Layout (little-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | u32 | resource type, 0 |
| 4 | s32 | version: -2 (Shogo / Blood 2), -3, -5 (NOLF and later) |
| 8 | u16 | width |
| 10 | u16 | height |
| 12 | u16 | mip-map count, 1–8 |
| 14 | u16 | section count |
| 16 | u32 | flags (0x400 = cube map) |
| 20 | u32 | user flags |
| 24 | 12 bytes | extra: texture group, mip-maps to use, pixel format (byte 26), non-S3TC mip offset, UI mip offset, texture priority, detail texture scale (float) and angle |
| 36 | 128 bytes | command string (versions -3 and -5 only) |

The mip-maps follow from largest to smallest, each half the size of the previous one (integer
halving).

- **Version -2 and -3**: always 8-bit palettized. 8 bytes, then a 256-entry palette of
  (unused, R, G, B), then the indices of every mip-map. The first byte is 0xFF in almost all real
  entries, so it is not treated as alpha.
- **Version -5**: pixel format byte 0 or 3 = BGRA 32-bit, 4/5/6 = DXT1/3/5, 7 = 8-bit with a 32-bit
  palette, which is stored in a section after the mip-maps as ARGB u32 values.
- **Cube maps**: faces 1–5 follow face 0's mip chain, each preceded by a 32-byte section header.

The writer stores version -5 BGRA32 with a box-filtered mip chain of up to 8 levels.

## Refused

- Resource type other than 0, versions other than -2, -3 and -5, a mip-map count of 0 or above 8.
- Pixel formats 1 (8-bit RGB), 2 (16-bit) and 8 (24-bit): named but undescribed in the sources.
- Unknown pixel formats, and cube maps with a 32-bit palette.
- Payloads shorter than the computed layout. The size is computed in 64-bit arithmetic and checked
  before any copy.

## Verification

- Real version -5 files were decoded locally (from freely distributed NOLF and LithTech tool
  samples) and compared with Pillow. Five BGRA32 files (64², 256², 512²) are identical. Five DXT1
  files (512², 256², 256 × 128) differ by at most 1 in a channel. That difference comes from the
  shared BC1 decoder's rounding of interpolated colours, not from the DTX layout.
- Four 128² version -2 textures carved from the Shogo demo resource file are identical to an
  independent decode (x, R, G, B palette, then indices). All 578 Shogo textures fit the layout.
- None of these files are committed. The tests use synthetic data.

## Unverified

- Version -3 (no sample).
- DXT3 and DXT5 on real files.
