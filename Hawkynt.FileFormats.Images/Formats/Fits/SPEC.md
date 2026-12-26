# FITS — tiled image compression (fpack, `.fz`)

This file covers the tiled image compression convention added for issue #704. Plain FITS
(primary arrays, IMAGE extensions, the document model) is described in the code's own remarks.

## Layout

A tile-compressed image is a `BINTABLE` extension with `ZIMAGE = T`, usually behind an empty
primary HDU (`NAXIS = 0`), which is what fpack writes:

- `ZBITPIX`, `ZNAXIS`, `ZNAXISn` give the image; `ZTILEn` the tile size (default: one row).
  Tiles run over the image with axis 1 fastest; tiles at the far edges are clipped. The table has
  exactly one row per tile.
- `ZCMPTYPE` names the codec; `ZNAMEi`/`ZVALi` its parameters (RICE_1 `BLOCKSIZE`, `BYTEPIX`;
  HCOMPRESS_1 `SCALE`, `SMOOTH`).
- Column `COMPRESSED_DATA` (`1PB`/`1QB`, `1PI` for PLIO_1) points into the heap at each tile's
  bytes. A tile of zero length falls back to `UNCOMPRESSED_DATA` (values of the column's own type)
  or `GZIP_COMPRESSED_DATA` (gzip of the big-endian floats, no shuffle).
- Floating-point images are quantised to integers per tile: `ZSCALE`/`ZZERO` columns (or
  keywords), `ZQUANTIZ` = `NO_DITHER`, `SUBTRACTIVE_DITHER_1` or `SUBTRACTIVE_DITHER_2`, seed
  `ZDITHER0`, null marker `ZBLANK` (column or keyword, -2147483647). Without `ZSCALE` and `ZZERO`,
  or with `ZQUANTIZ = 'NONE'`, the floats were gzipped losslessly.
- The image header comes back by dropping the table and compression keywords, restoring `ZSIMPLE`,
  `ZBITPIX`, `ZNAXIS*`, `ZEXTEND` and, for integer images, `ZBLANK` → `BLANK`.

| Codec | Read | Write |
|-------|------|-------|
| RICE_1 | yes, BYTEPIX 1, 2, 4 | integers, BYTEPIX = sample width |
| GZIP_1 | yes | integers and floats (lossless) |
| GZIP_2 | yes (byte unshuffle) | integers and floats (lossless) |
| HCOMPRESS_1 | yes, any scale, smoothing | integers, scale 0 (lossless) |
| PLIO_1 | yes | integers 0 to 2^24 - 1; unsigned 16-bit (BZERO 32768) offset as CFITSIO does |
| NOCOMPRESS | yes | refused: CFITSIO cannot read it |

`FitsFile.Compression` says how a file was read and makes the writer compress the same way;
`null` (the default, and what `FromRawImage` gives) writes a plain primary array as before.
`FitsDocumentFile` keeps a compressed HDU as its table (so writing the document keeps the
compression) and decompresses it when a plane is asked for.

## Details taken from CFITSIO

- RICE_1: split code 3/4/5 bits and escape 6/14/25 for 1/2/4 bytes a pixel; differences wrap at
  the pixel width. The encoder reproduces fpack's bytes exactly.
- HCOMPRESS_1: 8- and 16-bit tiles decode in 32-bit arithmetic (the stored sum truncated to 32
  bits), 32-bit tiles in 64-bit; results are clipped to the image type (0-255, ±32767) as CFITSIO's
  conversions do. `log2n` is computed through a float logarithm, as in the original.
- PLIO_1: an image with `BZERO = 32768` is decoded with 32768 subtracted (and encoded with it added).
- Dither: Park-Miller (16807, 2^31 - 1, seed 1), 10000 floats, check value 1043618065 at the
  10000th seed. Tile row r (1-based) starts at index `(r + ZDITHER0 - 2) mod 10000`, the offset
  index at `(int)(rand[seed] * 500)`; null pixels advance the sequence too.
  `SUBTRACTIVE_DITHER_2`'s zero marker (-2147483646) applies to 32-bit tiles only, as in CFITSIO.
  Unquantised value `((i - rand + 0.5) * ZSCALE + ZZERO)`, computed in double and rounded to
  float for `ZBITPIX = -32`. Null pixels come out with every bit set, as funpack writes them.
- A null pixel is compared at the width the tile decoded to (ZBLANK cast to byte or short).

## Provenance

- **Rung 1, converted:** CFITSIO (`ricecomp.c`, `fits_hcompress.c`, `fits_hdecompress.c`,
  `pliocomp.c`, `imcompress.c`; NASA licence, no US copyright claimed, free use with notice).
  See `THIRD-PARTY-NOTICE.Cfitsio.txt`. The Huffman code table and dither constants are copied
  exactly.
- **Rung 3:** the FITS tile compression convention (FITS registry, "Tiled Image Compression").

## Verification

- 27 synthetic fixtures (`Tests/.../Fits/Fixtures`, made by `gen.py` from numpy pictures with odd
  sizes, so edge tiles are partial): integer files written by fpack 1.7.0 (CFITSIO 4.08) — RICE_1
  in rows and 16x16 tiles, GZIP_1, GZIP_2, HCOMPRESS_1 lossless and at scale 4 and 8, PLIO_1 for
  bytes, unsigned 16-bit and a 32-bit mask, an RGB cube — and floating-point files written by
  astropy 7 (SUBTRACTIVE_DITHER_1 and _2, NO_DITHER, lossless GZIP_1/GZIP_2, HCOMPRESS_1 dithered,
  float64), because that fpack fails on its own placeholder ZDITHER0 when writing floats. The
  tests hold the SHA-256 of funpack's output for each; every one decodes exactly, with one
  exception: funpack 4.08 scrambles the 2-D quantised tiles that contain a null (f32_hcomp here,
  and astropy's own `compressed_with_nan.fits`), returning values up to 125 away from a picture
  quantised in steps of about 1, while astropy decodes them to within half a step. For that
  fixture the expected hash is astropy's, which this decoder matches.
- The astropy test files (`m13*.fits`, `compressed_with_nan.fits`, `comp.fits`,
  `compressed_image.fits`, `compressed_float_bzero.fits`; BSD-3) decode identically to astropy
  (and to funpack where funpack reads them); compared locally, not committed.
- The writer's RICE_1, HCOMPRESS_1 and PLIO_1 heaps are byte-identical to fpack's for the same
  tiles; its RICE_1, GZIP_1, GZIP_2 and HCOMPRESS_1 output is read back by funpack exactly (an
  Integration test, skipped where funpack is not installed).

Not verified: BYTEPIX 8, `UNCOMPRESSED_DATA` tiles (no writer at hand produces them), files with
more than three axes, the very old `NOISEBIT` RICE variant.
