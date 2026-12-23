# Progressive Graphics File (`.pgf`)

Issue #574. Read and write. PGF is xeraina's wavelet codec (libpgf), lossless at quality 0 and
lossy above. The extension is shared with Portfolio Graphics (Atari Portfolio `.pgf`); the two are
told apart by content (see Detection).

## Provenance

- **Rung 1, converted:** libpgf 7.26.50 (xeraina GmbH, LGPL-2.1-or-later), from the libpgf
  SourceForge release `libpgf-src-7.26.50`. Converted: `BitStream.h`, `Decoder.cpp`,
  `Encoder.cpp`, `Subband.cpp`, `WaveletTransform.cpp`, the header, colour and level code of
  `PGFimage.cpp`, and the layout constants of `PGFtypes.h`. See `THIRD-PARTY-NOTICE.Pgf.txt`.
- **Oracle:** libpgf 7.26.50 built locally (single-threaded) with a small driver that encodes raw
  bitmaps and decodes to libpgf's `GetBitmap` layout. The ten sample files of the libpgf
  "pgf-images" package (version byte 0x06) were decoded by both; they were used locally only and
  are not committed. The GPL-licensed `pgf` console tool was not used.

## Layout

```
"PGF" version(u8) headerSize(u32 LE if version has 0x20, else u16 LE)
header (16 bytes, little-endian):
  width u32, height u32, levels u8, quality u8 (0 lossless .. 31), bpp u8, channels u8,
  mode u8 (Photoshop image mode numbers + 17 RGBA, 18 Gray32, 19 RGB12, 20 RGB16),
  usedBitsPerChannel u8, codec version u16 (version 7: major | minor << 4 | build << 10)
[colour table: 256 x BGRx, indexed mode only]   [user data: rest of headerSize]
level lengths: levels x u32 (byte length of each level's data, coarsest first; informative)
per level, coarsest first, per channel: macro blocks of the subbands
  LL (coarsest level only), HL, LH, HH; each subband cut into 8x8 blocks in recursive quadrant
  order; coefficients fed to macro blocks of 16384 values.
macro block: u16 word count (ROI: u16 block size with bit 15 = tile end), u32 words (LE):
  bit-plane coded: per plane a significance pass coded plain, run-length (adaptive k) or as
  run-length signs; then refinement bits.
```

- Version flags: 0x02 version 2, 0x04 32-bit coefficients, 0x08 ROI tiling, 0x10 version 5
  (separate HL/LH blocks; before it HL and LH were interleaved 4x4), 0x20 version 6 (u32 header
  size), 0x40 version 7 (bit-exact bitmap packing). The reader takes 0x06 up to 0x7E.
- Levels 0: the samples are stored raw (i32, or i16 without 0x04).
- Colour: RGB-like modes are stored as reversible YUV (Y = (B + 2G + R) >> 2 - offset, U = R - G,
  V = B - G); above quality 3 the chroma is halved and quantized one step less.
- `PixelData` keeps libpgf's bitmap layout: BGR(A) byte order, 16-bit samples little-endian,
  rows of (width * bpp + 7) / 8 bytes, bitmaps MSB first.

## Detection

`"PGF"` plus a version byte that has the version-2 flag (0x02) set and neither 0x01 nor 0x80, or
is zero. Portfolio Graphics files have no magic (a 1920-byte screen dump) or start "PG\x01".

## Writer

Writes version 0x76 without ROI, like libpgf 7's default single-threaded encoder, with the same
level choice, quantization, chroma halving, block order and bit-plane coding. For the tested
modes the output is byte-identical with libpgf's (`Writer_MatchesLibpgfByteForByte` and a local
sweep of 702 encode/decode comparisons over modes 0-4, 9-13, 17, 19, 20, qualities 0, 2, 5 and
sizes 1x1 to 300x7).

## Refused

Image modes libpgf does not define, header bpp/channels that disagree with the mode, level
counts above 30, more than 2^28 samples, and macro blocks longer than 16384 words, all before
any allocation.

## Unverified

- Bitmap (mode 0) polarity: libpgf stores bits as given; this reader maps 1 to white, as
  FreeImage's default 1-bit palette does. No sample settles it.
- CMYK and Lab conversion to RGB for `ToRawImage` are this package's (naive CMYK, D50 Lab);
  the stored samples themselves match libpgf.
- Mode 32-bit grey (18) was not produced by the oracle sweep.
