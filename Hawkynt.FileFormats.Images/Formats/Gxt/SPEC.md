# PS Vita GXT

Issue #771. Read and write.

## Sources

- **Rung 1 / 3:** vitasdk `psp2/gxt.h` and `gxm.h` (MIT) — `SceGxtHeader`, `SceGxtTextureInfo`,
  `SceGxmTextureBaseFormat`, swizzle-mode and texture-type values.
- **Rung 1, converted:** Scarlet `GXT.cs` / `PSVita.cs` and GXTConvert (MIT) — palette placement,
  texture-info layouts of header versions 1.01/2.01/3.01, texture-type handling and the Vita Morton
  order ("unswizzle logic by FireyFly").
- **Rung 2, layout only:** Vita3K `format.cpp` (GPL-2.0) — the 32×32 tile order and the linear
  stride rule (width rounded up to 8 texels). No code taken.

## Layout (little-endian)

```
0x00 'GXT\0'  0x04 version  0x08 texture count  0x0C data offset  0x10 data size
0x14 P4 palette count  0x18 P8 palette count  0x1C pad
0x20 texture-info records, 0x20 bytes each:
     data offset, data size, palette index, flags, then (3.01) type, format,
     u16 width, u16 height, u8 mip count, 3 pad bytes
```

Bytes between the records and the data offset (a Bandai Namco `BUV` chunk where present) are kept
as `Extra`. The shared palettes close the data region: all P4 palettes (16 × 32-bit), then all P8
palettes (256 × 32-bit); a texture picks one with its palette index.

Header versions 1.01 and 2.01 are read as GXTConvert reads them: the base format nibble from the
second control word (always a compressed 0x8x format), power-of-two dimensions from its exponents
and the type from the third word.

`format` = base format (top byte) | component swizzle (bits 12–14):

- Four-component formats (U8U8U8U8, U4U4U4U4, U1U5U5U5, U2U10U10U10, and P4/P8 palette entries):
  the swizzle names the fields from the most significant end — ABGR, ARGB, RGBA, BGRA, 1BGR, 1RGB,
  RGB1, BGR1 — the alpha position carrying the alpha width (8, 4, 1, 2 bits). So U8U8U8U8_ABGR
  is bytes R, G, B, A and _ARGB is bytes B, G, R, A.
- Three-component (U5U6U5, U8U8U8): BGR (R in the low bits) or RGB.
- One- and two-component (U8, U8U8, UBC4, UBC5): the swizzle letters name the A, B, G, R outputs
  (000R, 111R, RRRR, 0RRR, 1RRR, R000, R111, R; GR, 00GR, GRRR, RGGG, GRGR, 00RG); R is the low byte.

Texture types:

| Type | Order |
| --- | --- |
| 0x00000000 swizzled, 0xA0000000 swizzled-arbitrary, 0x40000000 / 0xE0000000 cube | Morton order over the power-of-two-padded size, x on the odd bits, y on the even ones, squares of the smaller side following each other along the longer one; cubes decode face 0 |
| 0x60000000 linear | rows of width rounded up to 8 texels (block formats: rows of blocks) |
| 0x80000000 tiled | 32×32-texel tiles in rows, rows inside a tile |

Block formats (UBC1–5, ETC1) reorder 4×4 blocks with the same functions; PVRTC carries its own
order and is decoded on its power-of-two rectangle. Decoders: shared `Bc1`–`Bc5`, `Etc1`, `Pvrtc`.

## Writer

`FromRawImage` writes one linear U8U8U8U8_ABGR texture (lossless), header version 3.01.
`GxtWriter` serialises any model: header 3.01, records, `Extra`, texture data, P4 then P8 palettes.
Files read as 1.01/2.01 are written back as 3.01.

## Refused (`NotSupportedException`, by name)

- PVRTC-II (0x82/0x83): the repository has no PVRTC-II decoder.
- YUV420/YUV422 (0x90–0x92), signed formats (S8, SBC4, SBC5, …), float and 16/32-bit-per-channel
  formats, U8U3U3U2.
- Linear-strided textures (0xC0000000): the stride is not stored in the file.
- Tiled block-compressed textures: no source describes their tile layout.

Truncated headers, records or palettes outside the data, impossible counts and texture sizes larger
than the stored bytes are `InvalidDataException`, checked before allocating.

## Verification

- `icelogo-color.gxt` (netwarm007/GameEngineFromScratch, MIT; 256×256 U8U8U8U8_ARGB, swizzled)
  decoded and compared with the same repository's `icelogo-color.bmp` box-filtered to 256×256:
  mean absolute error 2.8/255. Swapping the Morton bit roles (as Vita3K's code reads) gives 42, so
  the x-on-odd-bits order is the one confirmed by real data. `icelogo-normal.gxt` against
  `icelogo-normal.bmp`: 1.4. `cubemap.gxt` (cube, 9 levels) decodes
  face 0. Hashes of the decoded output are kept in the tests, which run when
  `SONY_TEXTURE_SAMPLES` points at those files (the files are not committed).
- Every other path is covered by hand-built vectors.

## Unverified

- Tiled order and the linear stride rule (Vita3K-derived; no real file).
- Header versions 1.01 and 2.01 (no file).
- PVRTC GXT textures and UBC4/UBC5/ETC1 swizzled layouts (no file).
- `BUV` sub-rectangles are kept but not exposed as images.
