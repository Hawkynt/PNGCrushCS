# PS4 GNF

Issue #769. Read and write; linear and 1D-thin micro-tiled surfaces only.

## Sources

- **Rung 1, converted:** Scarlet `GNF.cs` (MIT) — header reading and the image-descriptor (T#)
  field positions, data/number-format and destination-select handling.
- **Rung 1, converted:** AMD addrlib (MIT, Mesa `src/amd/addrlib`) — `ComputePixelIndexWithinMicroTile`
  and the 1D micro-tiled address (`ComputeSurfaceAddrFromCoordMicroTiled`), in
  `Codecs/ConsoleTextures/TextureSwizzle.cs`.
- **Rung 2, constants only:** shadPS4 `tiling.h` / `resource.h` (GPL-2.0) — the PS4 tile-mode index
  numbering (which of the 32 indices are linear, 1D thin, 2D, PRT, thick and their micro-tile
  type). No code taken.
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
3: dst_sel X/Y/Z/W 0–11 (3 bits each: 0 zero, 1 one, 4–7 component X–W), last level 16–19,
tiling index 20–24, type 28–31; 4: pitch − 1 13–26; 7: data size (the format stores it in the
otherwise unused last dword). A size of 0, or one running past the file, takes the rest of the file.

Data formats decoded: 8, 8_8, 8_8_8_8, 5_6_5, 1_5_5_5, 4_4_4_4 (UNORM / SRGB, components X at the
low end), BC1–BC5, BC7 (to RGBA), BC6H (UFLOAT for FLOAT, SFLOAT for SNORM; to half-float RGB).
Components are routed to R, G, B, A by dst_sel; SRGB is not linearised (pixels stay sRGB-encoded).

Tile modes:

| Index | Mode | Handling |
| --- | --- | --- |
| 8, 31 | display linear aligned / general | rows at `pitch` elements |
| 5 | depth 1D thin | 8×8 micro tiles, non-displayable order |
| 9 | display 1D thin | 8×8 micro tiles, displayable order |
| 13 | thin 1D thin | 8×8 micro tiles, non-displayable order |

Micro tiles sit in rows, pitch rounded up to 8 elements; inside a tile the element order is addrlib's
for the element size. Block formats tile 4×4 blocks the same way with 64/128-bit elements.

## Writer

`FromRawImage` writes one 8_8_8_8 UNORM texture, display-linear-aligned, pitch rounded up to 8
(lossless). `GnfWriter` serialises any model: a 256-byte header, textures on 256-byte boundaries,
dword 0 and dword 7 of each T# rewritten to the offset and size it wrote.

## Refused (`NotSupportedException`, by name)

- Macro-tiled modes: depth 2D (0–4), PRT (6, 7, 11, 12, 16–18), display/thin 2D and 3D (10, 14, 15),
  thick (19–26). These need the PS4 pipe/bank configuration and macro-tile tables, which addrlib
  holds but which were not converted here.
- Other data formats (16-bit and 32-bit per channel, float, 10_10_10_2, 11_11_10, depth, …) and
  number formats other than UNORM/SRGB for the plain formats.

Truncated headers, counts past the header, descriptors whose data lies outside the file and sizes
whose texel data exceeds the stored bytes are `InvalidDataException`, checked before allocating.

## Verification

- Two real files from netwarm007/GameEngineFromScratch (MIT), both 512×512 with tile mode 13:
  `icelogo-color.gnf` (BC3 SRGB, 10 levels) decodes to within a mean absolute error of 0.06/255 of
  the same repository's `icelogo-color.bmp`; `icelogo-normal.gnf` (8_8_8_8 SRGB) decodes identical
  to `icelogo-normal.bmp`, which pins the 1D-thin micro-tile order at 32 bits per element. Its
  descriptor fields are also checked by hand in the tests. Hashes of both decodes are kept in a
  test that runs when `SONY_TEXTURE_SAMPLES` points at the files (they are not committed).
- 1D-thin orders are additionally covered by tests built from the addrlib-derived index function.

## Unverified

- Packed 16-bit formats' component order (X at the low end) — no sample.
- Display 1D thin and depth 1D thin — no sample; only thin 1D thin was seen in a real file.
- Only level 0 of texture 0 is decoded per image; mip levels and array slices are not exposed.
