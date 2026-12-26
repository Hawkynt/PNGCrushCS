# Sega GVR texture (GameCube / Wii)

Issue #775. Read and write.

## Provenance

- Rung 1, converted: PuyoTools (C#, MIT) `Textures/Gvr` — header parsing, GBIX/GCIX/GVRT chunk
  layout, flag and format codes, mipmap chain, GVPL palette file, and the GX texel codecs. See
  `THIRD-PARTY-NOTICE.Gvr.txt`.
- Rung 4: YAGCD chapter 17 "Texture formats" for the GX block shapes and CMPR tiling; the
  PuyoTools GVR wiki (Google Code archive) for the header.
- Rung 2, consulted only: Dolphin's `TextureDecoder_Generic.cpp` (GPL-2.0+) for the hardware's
  channel widening by bit replication. gvrtex and GvrTool (MIT) derive from PuyoTools and were not
  needed. sa_tools' TextureLib carries no licence file at its root, so it was not used.

The GX decoder is shared: `FileFormat.Core/BlockDecoders/GxTextureCodec.cs` handles every GX
format (I4, I8, IA4, IA8, RGB565, RGB5A3, RGBA8, C4, C8, C14X2, CMPR) and the three palette formats,
for GVR now and for TPL (#748), BTI (#765) and TEX0 (#767) later. CMPR sub-blocks are converted to
ordinary BC1 blocks (colours byte-swapped, the 2-bit indices of each row reversed) and decoded by
`Bc1Decoder`.

## Layout

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | `GBIX` or `GCIX` (optional chunk) |
| 4 | 4 | chunk length − 8, little-endian (8) |
| 8 | 4 | global index, big-endian |
| 12 | 4 | padding |
| +0 | 4 | `GVRT` |
| +4 | 4 | chunk length − 8, little-endian |
| +8 | 2 | nought |
| +10 | 1 | palette format (high nibble), flags (low nibble: 1 mipmaps, 2 external palette, 8 internal palette) |
| +11 | 1 | GX data format |
| +12 | 2 | width, big-endian |
| +14 | 2 | height, big-endian |
| +16 | … | internal palette (2 bytes an entry, big-endian), the full-size level, then smaller levels largest first, each at least 32 bytes |

## Behaviour

- Detection by signature: `GVRT` at 0, or after a GBIX/GCIX chunk. The GBIX length is not trusted
  alone: GVRT is looked for at 8 + length and then at 16. A Dreamcast PVR (GBIX + `PVRT`) is not claimed.
- Unknown data formats, unknown internal palette formats, sides above 8192 and data shorter than the
  stated size are refused before allocating. A truncated mipmap chain keeps its complete levels.
- External palettes are read from the `.gvp` beside the file when read by path; without it an
  indexed texture is drawn with a grey ramp, as PuyoTools does.
- Partial blocks are padded to whole blocks (PuyoTools assumes whole blocks).
- Pixel data is kept as stored, so a file read and written again is byte-identical except that the
  GBIX padding is written as nought. `FromRawImage` writes lossless RGBA8 with a GBIX index of nought.

## Deviations and unverified points

- Channels are widened by bit replication, as the hardware and `Bc1Decoder` do. PuyoTools scales
  with `v * 255 / max` truncated, which differs by one in some values; CMPR's two interpolated
  colours use `Bc1Decoder`'s rounding `(2a + b + 1) / 3`, PuyoTools truncates, and the hardware
  blends 3/8–5/8. Expect ±1 against PuyoTools and a few units against Dolphin there.
- Intensity formats decode as opaque grey (PuyoTools); the hardware also feeds intensity to alpha.
- The RGB5A3 encoder stores alpha 224–255 as opaque RGB555.
- No real GVR file was available (the issue found no public corpus).

## Verification

PuyoTools (MIT, master, built locally) is the oracle, both ways; the files and PuyoTools' decodes are
committed under the tests' `Formats/Gvr/Fixtures` (`GvrPuyoToolsTests`):

- PuyoTools' encoder wrote synthetic 32×32 and 24×16 gradients with alpha in every format it encodes
  (I4, I8, IA4, IA8, RGB565, RGB5A3, ARGB8888, DXT1/CMPR, C4 and C8 with each palette format,
  internal and external `.gvp`), with GBIX, GCIX or no index chunk, and one DXT1 mipmap chain. This
  reader decodes every level: identical for I4, I8, IA4, IA8, RGBA8 and IA8 palettes, within 1 for the
  5- and 6-bit channels of RGB565/RGB5A3 and their palettes, within 2 for CMPR (the deviations
  above). Each file is written back byte for byte.
- PuyoTools' decoder read files this writer made: every direct format with a full mipmap chain,
  C4/C8 with each internal palette format, and `FromRawImage`'s RGBA8 — same tolerances; RGBA8 identical.
- PuyoTools itself fails on mipmap levels smaller than one block, in its encoder for every format
  but DXT1 and in its decoder for all of them; those small levels are checked by the shared level
  layout only (also used by BTI and TPL, which wimgt checked).
