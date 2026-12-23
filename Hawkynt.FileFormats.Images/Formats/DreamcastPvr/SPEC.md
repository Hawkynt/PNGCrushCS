# Sega Dreamcast / Naomi PVR texture

Issue #774. Read and write.

## Provenance

- Rung 1, converted: PuyoTools (C#, MIT) `Textures/Pvr` — chunk layout, data-format codes, twiddle
  order, VQ and small-VQ layout, palettized layouts, mipmap order and 1x1 padding, PVPL palettes.
- Rung 1, converted: KallistiOS pvrtex (C, KOS licence = new BSD) — YUV422 decoding and its pairing
  in twiddled data, bump-map decoding, small-VQ codebook sizes; its `file_pvr.h` confirms
  PuyoTools' numbering (5 = 4-bit, 7 = 8-bit palettized). See `THIRD-PARTY-NOTICE.DreamcastPvr.txt`.
- Rung 4: PuyoTools wiki "PVR Texture", KallistiOS texture-format docs, dreamcast.wiki
  "Texture Formats".
- sa_tools' TextureLib was named as a rung-1 source in the issue, but no licence was found in the
  repository, so none of its code was used.

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | `GBIX` (optional chunk) |
| 4 | 4 | chunk length − 8 (8; some files state 0 for a 16-byte chunk) |
| 8 | 4 | global index |
| 12 | 4 | padding |
| +0 | 4 | `PVRT` |
| +4 | 4 | chunk length − 8 (not trusted: some files state 0) |
| +8 | 1 | pixel format: 0 ARGB1555, 1 RGB565, 2 ARGB4444, 3 YUV422, 4 bump (palette entries: also 6 ARGB8888) |
| +9 | 1 | data format: 1/2 square twiddled (+mipmaps), 3/4 VQ, 5/6 4-bit palettized, 7/8 8-bit palettized, 9/10 rectangle, 11/12 stride, 13 rectangle twiddled, 16/17 small VQ, 18 square twiddled with mipmaps (alternative padding) |
| +10 | 2 | nought |
| +12 | 2 | width |
| +14 | 2 | height |
| +16 | … | VQ codebook (256 × 8 bytes, fewer for small VQ), smaller levels smallest first, then the full-size level |

Twiddling is Morton order with y in the even bits; rectangles are runs of squares along the longer
side. A VQ index covers a 2x2 square; its codebook entry holds the four texels in twiddled order.
The 1x1 mipmap is padded to a 2x1 level (data 2), a 2x2 level (data 6, 8 and 18) or not at all (VQ).

## Behaviour

- Shares `.pvr` with PowerVR SDK v3 (`Formats/Pvr`, magic `PVR\x03`). Detection is by signature:
  `PVRT` at 0, or after a GBIX chunk, looked for at 8 + its length and then at 16. PowerVR v3 files
  are never claimed and stay with `Formats/Pvr`.
- Only the full-size level is decoded. Palettized textures take the `.pvp` beside the file when
  read by path, otherwise a grey ramp (as PuyoTools).
- Refused by name: unknown data formats, unknown texel formats, twiddled or VQ textures whose
  sides are not powers of two, mipmapped textures that are not square, sides above 8192, and data
  shorter than the layout needs (checked before allocating). RLE-wrapped PVR files (PuyoTools'
  compression wrapper, magic at offset 4) are not recognised.
- Data formats 10 and 12 decode as 9 and 11: the hardware has no mipmaps for rectangles.
- The writer keeps the stored data, so a file read and written again is identical apart from the
  GBIX chunk, which is always written as 16 bytes with length 8 and padding nought.
  `FromRawImage` writes twiddled RGB565/ARGB1555/ARGB4444 (by the alpha the picture uses) for
  power-of-two sides and a row-major rectangle otherwise, which the hardware only accepts at
  stride-compatible widths.

## Verified and unverified

- `star.pvr` (KallistiOS `examples/dreamcast/gldc/nehe/nehe09`, KOS licence: GBIX length 0, PVRT
  length 0, RGB565 VQ 128x128) and `glass.pvr` (nehe06, RGB565 rectangle 128x128) were decoded and
  inspected; `star.pvr` is kept as a regression test with its decoded hash.
- pvrtex and PuyoTools' CLI could not be built here, so no tool comparison ran; YUV422, bump,
  palettized and mipmapped layouts are checked against hand-computed vectors only.
- The 1x1 level of a mipmapped YUV texture is RGB565 (pvrtex); only the full-size level is
  decoded, so this does not arise.
