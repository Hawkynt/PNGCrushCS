# PS4 GNF

Issue #769. Read and write. Every PS4 tile mode (linear, 1D thin/thick, 2D/3D thin/thick/extra-thick,
PRT), mip levels, cube faces, array and depth slices; plain, packed, wide, float and BC formats.

## Sources

- **Rung 1, converted:** Scarlet `GNF.cs` (MIT) — header reading and the image-descriptor (T#)
  field positions, data/number-format and destination-select handling.
- **Rung 1, converted:** AMD addrlib (MIT, Mesa `src/amd/addrlib`, `addrlib1.cpp`, `egbaddrlib.cpp`,
  `siaddrlib.cpp`) — `ComputePixelIndexWithinMicroTile` (thin and thick orders),
  `ComputeSurfaceAddrFromCoordMicroTiled`, `ComputeSurfaceAddrFromCoordMacroTiled`,
  `ComputeBankFromCoord`, the SI/CI `ComputePipeFromCoord`, and the pitch/size rules
  `HwlGetPitchAlignmentLinear`, `HwlGetSizeAdjustmentLinear`, `HwlGetSizeAdjustmentMicroTiled`; in
  `Codecs/ConsoleTextures/TextureSwizzle.cs` and `GnfTiling.cs`.
- **Rung 2, constants and layout facts only:** shadPS4 (GPL-2.0) `amdgpu/tiling.h`, `tiling.cpp`,
  `resource.h`, `texture_cache/tile.h` — the PS4 tile-mode table (array mode, micro-tile order, pipe
  layout, sample split, depth tile split per index), the bank tables of the sixteen macro tile modes,
  the macro-tile-mode selection formula, the T# fields for depth/pow2pad/arrays, and the level layout
  (levels one after another with all slices of a level together; level width from the pitch; a
  macro-tiled level smaller than one macro tile is stored micro-tiled). No code taken.
- image2gnf (the tool that wrote the sample files) was read to confirm the header fields.

## Layout (little-endian)

```
0x00 'GNF '   0x04 u32 size of the rest of the header (0xF8: header ends at 0x100)
0x08 u8 version (2)   0x09 u8 texture count   0x0A u8 alignment (log2, 8 = 256)   0x0B pad
0x0C u32 file size
0x10 one 32-byte T# per texture; the rest of the header up to 8 + size is user data (kept)
```

T# fields used (dword: bits): 0: base address >> 8, the texture's offset from the end of the
header; 1: data format 20–25, number format 26–29; 2: width − 1 0–13, height − 1 14–27;
3: dst_sel X/Y/Z/W 0–11 (3 bits each: 0 zero, 1 one, 4–7 component X–W), base level 12–15, last
level 16–19, tiling index 20–24, pow2pad 25, type 28–31 (9 2D, 10 3D, 11 cube, 13 2D array,
14/15 MSAA); 4: depth − 1 0–12 (depth of a 3D texture, slices of an array, cubes of a cube map),
pitch − 1 13–26; 5: base array 0–12, last array 13–25; 7: data size (the format stores it in the
otherwise unused last dword). A size of 0, or one running past the file, takes the rest of the file.

### Pictures

Every texture yields one picture per level per slice: textures in file order, inside each the levels
from the largest (last level + 1 of them, at most the full chain), inside each level its slices —
array slices, six faces per cube (+X −X +Y −Y +Z −Z), or the depth slices of a 3D texture (halving
per level). Pictures whose level lies past the stored bytes are not counted (the first picture of a
texture always is, so a short texture reports why when decoded).

### Formats

Fields are listed from the most significant end, so component X sits in the lowest bits (5_6_5 is
X5 Y6 Z5 from bit 0; 10_11_11 is X11 Y11 Z10; 2_10_10_10 is X10 Y10 Z10 W2). Components are routed
to R, G, B, A by dst_sel.

| Data formats | Number formats | Picture |
| --- | --- | --- |
| 8, 8_8, 8_8_8_8, 5_6_5, 1_5_5_5, 5_5_5_1, 4_4_4_4, 4_4, 6_5_5 | UNORM, SRGB | RGBA32 (fields widened by bit replication; SRGB stays encoded) |
| 16, 16_16, 16_16_16_16, 10_10_10_2, 2_10_10_10 | UNORM, SRGB | RGBA64 |
| any of the above, 32, 32_32, 32_32_32, 32_32_32_32 | SNORM, UINT, SINT, USCALED, SSCALED, 32-bit UNORM | RGBA float (SNORM clamped at −1; integers as their values) |
| 16…, 32… | FLOAT | RGBA float (IEEE half / single) |
| 10_11_11, 11_11_10 | FLOAT | RGBA float (unsigned 11/10-bit floats, 5-bit exponent) |
| 5_9_9_9 | FLOAT | RGBA float (shared exponent, mantissas in X/Y/Z) |
| BC1, BC2, BC3, BC4, BC5, BC7 | UNORM, SRGB | RGBA32 |
| BC6 | FLOAT (unsigned), SNORM (signed) | half-float RGB |

### Tile modes

| Index | Mode | Layout |
| --- | --- | --- |
| 8 / 31 | display linear aligned / general | rows; aligned pitch is a multiple of max(8, 64 / bytes) and a slice a multiple of max(64, 256 / bytes) elements |
| 5, 9, 13 | depth / display / thin 1D thin | 8×8 micro tiles in rows (depth and thin: Morton order; display: scan-out order per element size) |
| 19 | thick 1D thick | 8×8×4 micro tiles, thick order |
| 0–4 | depth 2D thin, tile split 64–1024 bytes | macro tiles, 8 pipes (P8_32x32_16x16) |
| 10, 14 | display / thin 2D thin | macro tiles, P8_32x32_16x16, sample split 2 |
| 15 | thin 3D thin | macro tiles, P8_32x32_8x16, pipe and bank rotation per slice |
| 6, 7, 12, 17, 18 | 2D/3D thin PRT | macro tiles, tile-split bank rotation only |
| 11, 16 | display / thin thin PRT | macro tiles, P8_32x32_8x16, addresses repeat per macro tile |
| 20, 21, 25, 26 | 2D/3D thick and extra thick | macro tiles 4 or 8 slices deep |
| 22, 23, 24 | thick PRT | as above, PRT rules |

Inside a macro-tiled surface the macro-tile mode follows from the element size: tile bytes =
min(tile split, 64 × thickness × bytes), where the tile split is the mode's depth split or
max(256, sample split × 64 × thickness × bytes) capped at 1024; mode index = log2(tile bytes / 64),
plus 8 for PRT. Its bank height, bank count and aspect give the macro tile size
(8 × pipes × aspect by 8 × bank height × banks / aspect elements). Addresses use a 256-byte pipe
interleave and no base bank/pipe swizzle.

Levels follow one another; each holds all its slices (rounded up to the tile thickness). A level's
width is the pitch (not the width) shifted by the level, rounded to blocks; with pow2pad, widths,
heights, depths and the slice count go up to powers of two. Macro-tiled levels pad to whole macro
tiles; a level below level 0 narrower or lower than one macro tile is stored 1D-tiled instead
(thickness at most 4). Micro-tiled levels pad to 8×8 and widen until a slice fills whole 256 bytes.

## Writer

`FromRawImage` writes one 8_8_8_8 UNORM texture, display-linear-aligned, pitch padded by the linear
rules above (lossless). `GnfWriter` serialises any model: a 256-byte header, textures on 256-byte boundaries,
dword 0 and dword 7 of each T# rewritten to the offset and size it wrote.

## Refused (`NotSupportedException`, by name)

- Tile-mode indices 27–30 (unused on PS4).
- Depth formats (8_24, 24_8, X24_8_32), FMASK formats, the subsampled GB_GR / BG_RG, the 1-bit
  formats and the 32_AS_* aliases.
- 32_32_32 (96-bit) in tiled modes; addrlib stores those as three 32-bit elements. Linear is decoded.
- Multisampled textures (types 14, 15), signed BC4/BC5, number formats that make no sense for a
  format (FLOAT on 8-bit fields, UNORM on the float-only packed formats).

Truncated headers, counts past the header, descriptors whose data lies outside the file and sizes
whose texel data exceeds the stored bytes are `InvalidDataException`, checked before allocating.

## Verification

- Two real files from netwarm007/GameEngineFromScratch (MIT), both 512×512 with tile mode 13:
  `icelogo-color.gnf` (BC3 SRGB, 10 levels) decodes to within a mean absolute error of 0.06/255 of
  the same repository's `icelogo-color.bmp`; `icelogo-normal.gnf` (8_8_8_8 SRGB) decodes identical
  to `icelogo-normal.bmp`, which pins the 1D-thin micro-tile order at 32 bits per element. Its
  descriptor fields are also checked by hand in the tests. Hashes of both decodes are kept in a
  test that runs when `SONY_TEXTURE_SAMPLES` points at the files (they are not committed).
- The level layout is pinned by the same two files: their stored sizes (0x56800 and 0x155800 bytes)
  equal the computed totals of all ten levels, and every level of both decodes close to a box-filtered
  reduction of the BMP (mean absolute error at most 5.8 of 255 for the BC3 file, 1.8 for the
  8_8_8_8 file; a wrong level offset gives noise). Hashes of levels 1, 5 and 9 are kept in a test.
- Element orders and level layouts of 31 configurations covering every tile family, element sizes
  8–128 bits, mips, arrays, depth and pow2pad were compared with a local transliteration of
  shadPS4's `tiling.comp` and `ComputeImageSize` (GPL-2.0, not committed); the hashes it produced
  are kept in a test. shadPS4 is an independent implementation of the same addrlib rules.

## Unverified

- No real macro-tiled, thick, cube, array or wide-format GNF file was available; those paths are
  checked against addrlib's arithmetic and the shadPS4-derived oracle only.
- PRT 2D/3D modes (6, 7, 12, 17, 18, 23, 24): shadPS4 folds coordinates into one macro tile for every
  PRT mode, addrlib only for the plain PRT modes (11, 16, 22). This reader follows addrlib.
- Packed formats' component order beyond 5_6_5/4_4_4_4/8_8_8_8 (5_5_5_1, 4_4, 6_5_5, 10_10_10_2,
  11_11_10) is derived from the naming rule, not from a sample.
- A base bank/pipe swizzle (none in the known files) is not applied; Neo (PS4 Pro) alternate tile
  modes are not handled.
