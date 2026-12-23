# TIFF — compressions beyond the baseline

This file covers the compressions added for issues #583 and #584. The baseline (none, PackBits,
LZW, Deflate, CCITT, JPEG) is described in the code's own remarks.

| Code | Name | Read | Write | Codec |
|------|------|------|-------|-------|
| 34925 | LZMA | yes | yes (`TiffCompression.Lzma`) | `Codecs/Lzma`: .xz container + LZMA2 |
| 50000 | ZSTD | yes | yes (`TiffCompression.Zstd`) | `Codecs/Zstd` |
| 34661 | JBIG | yes | yes (`TiffCompression.Jbig`) | `Formats/Jbig` |
| 50001 | WebP | yes | yes, lossless (`TiffCompression.WebP`) | `Formats/WebP` |
| 50002, 52546 | JPEG XL | yes | yes, as 50002 (`TiffCompression.JpegXl`) | `Formats/JpegXl` |
| 34712 | JPEG 2000 | yes | yes (`TiffCompression.Jpeg2000`) | `Formats/Jpeg2000` |
| 33003, 33005 | Aperio JPEG 2000 (YCbCr, RGB) | yes | no | `Formats/Jpeg2000` |
| 34887 | LERC | yes | see below | `Codecs/Lerc` |
| 34676 | SGILOG (LogL, LogLuv32) | yes | yes (`TiffCompression.SgiLog`) | `TiffSgiLog` |
| 34677 | SGILOG24 | yes | no | `TiffSgiLog` |
| 32909 | PixarLog | yes | yes (`TiffCompression.PixarLog`) | `TiffPixarLog` |

## Provenance

- **Rung 1, converted:** libtiff 4.7 (`tif_luv.c`, `uvcode.h`, `tif_pixarlog.c`; libtiff's
  permissive licence). See `THIRD-PARTY-NOTICE.SgiLog.txt` and `THIRD-PARTY-NOTICE.PixarLog.txt`.
  The uv bin table and every constant are copied exactly.
- **Rung 1, converted:** Esri LERC (`Lerc2.cpp`, `BitStuffer2.cpp`, `Huffman.cpp`, `BitMask.cpp`,
  `RLE.cpp`; Apache-2.0). See `THIRD-PARTY-NOTICE.Lerc.txt`.
- **Rung 1, public domain:** the LZMA SDK (Igor Pavlov) for the range coder and LZMA2 decoding.
  The .xz File Format 1.2.1 (Lasse Collin, Igor Pavlov) for the container.
- **Rung 1, reference:** libtiff's `tif_lzma.c`, `tif_zstd.c`, `tif_jbig.c`, `tif_webp.c`,
  `tif_jxl.c` (via GDAL) and `tif_lerc.c`, for what each strip holds. tifffile (BSD-3-Clause)
  and OpenSlide (LGPL-2.1, rung 2, documentation only) for 34712, 33003 and 33005.
- **Oracles:** libtiff 4.7.2 (`tiffcp`, `tiffinfo`, and a C program built against it that
  writes and dumps SGILOG and PixarLog files). tifffile 2026.12.12 with imagecodecs 2026.11.11 for
  digests of the decoded samples of GDAL's autotest files (MIT), which are committed as fixtures.
  tifffile also read this writer's LERC (uint8 RGB, uint16, float32), JPEG XL (8-bit RGB, 16-bit
  grey), JPEG 2000, WebP (RGBA), ZSTD and LZMA output back bit-exactly (checked once by hand; not in
  CI). libtiff's `tiffcp` reads this writer's LZMA, ZSTD, WebP, SGILOG, PixarLog (8-bit and float) and JBIG output
  in the Integration tests. The local libtiff has no JPEG XL, LERC or JPEG 2000.

## What each strip holds

- **LZMA:** a complete .xz stream. Only the LZMA2 filter is read, optionally behind the delta
  filter that libtiff puts in front of it. Other filters (BCJ, ARM and so on) are refused by name.
  The checks CRC-32, CRC-64 and SHA-256 are verified. The writer emits one block with no check,
  like libtiff's default. Its encoder is a simple greedy LZMA2 encoder: valid, but larger than xz's
  output.
- **ZSTD:** one Zstandard frame. The predictor applies as for Deflate.
- **JBIG:** a complete single-plane, single-resolution JBIG image entity, whose bits are the
  strip's rows unchanged.
- **WebP:** a WebP file. 8-bit RGB or RGBA only. Alpha missing from the stream comes out opaque. The writer uses lossless VP8L.
- **JPEG XL:** a bare codestream per strip, one per plane when planes are separate. 16-bit
  samples come out little-endian.
- **JPEG 2000:** a raw codestream (`FF 4F`). 33003 is converted from full-range BT.601 YCbCr, as
  OpenSlide does. A 34712 strip that is not a codestream is refused.
- **LERC:** a LERC2 blob, optionally deflated or Zstandard-compressed, as LercParameters (50674)
  states. As in libtiff, an 8-bit picture with a final unassociated alpha sample takes its alpha
  from the LERC mask, and invalid float pixels become NaN.
- **SGILOG:** each row's byte planes, most significant first, each run-length coded. LogL is
  16 bits a pixel and LogLuv32 32 bits. SGILOG24 is three uncoded bytes a pixel.
- **PixarLog:** a zlib stream of 11-bit tokens as 16-bit words in the file's byte order,
  differenced per channel along each row.

## Sample formats

SGILOG always decodes to 32-bit floats (the SampleFormat tag is set to 3), whatever BitsPerSample
the file states. LogL decodes to luminance Y. LogLuv decodes to XYZ, which is turned into linear RGB with libtiff's
CCIR-709 matrix (the one in `XYZtoRGB24`, without its gamma). A float file with a LogLuv
photometric and no compression is converted the same way. PixarLog decodes to the file's own
BitsPerSample: 8 or 16 bits, or 32-bit float. `TiffFile.SampleFormat` carries the tag.
`ToRawImage` turns 16-, 32- and 64-bit float samples into `GrayF32`, `GrayAlphaF32`, `RgbF32` or `RgbaF32`.

`FromRawImage` stores RGB, RGBA, grey and grey with alpha at 8 or 16 bits, palettes of 256 and two
colours, as they are. Alpha is one unassociated extra sample (ExtraSamples 2); grey with alpha is
MinIsBlack with two samples, as ImageMagick writes it. Other pictures with alpha become RGBA, a palette
with transparent entries included; the rest become RGB. `RawImage` holds sixteen-bit samples
big-endian and `TiffFile.PixelData` little-endian, as the decoder returns them and the writer stores
them: both directions swap. libtiff's `raw2tiff` and `tiffinfo -d` agree on 16-bit grey both ways,
and `tiff2rgba` reads the alpha.

The SGILOG writer turns integer samples into floats in 0–1 first. For colour it uses the inverse of
the same matrix, so RGB written as LogLuv reads back as RGB. It writes with no dithering, so the output is
deterministic.

## Refused

- SGILOG with planes stored separately, or with a photometric other than LogL (one sample) or
  LogLuv (three samples).
- PixarLog's 11- and 12-bit "PICIO" data formats.
- JPEG 2000 at more than 8 bits. JPEG XL whose component count or depth differs from the
  TIFF's. LERC whose blob size, data type or depth differs from the TIFF's.

## Unverified

- 33003 and 33005: no Aperio sample was available. Both follow OpenSlide's documentation.
- SGILOG24 writing is not provided. Its encoder needs libtiff's out-of-gamut table, and no
  reader prefers it to SGILOG.
