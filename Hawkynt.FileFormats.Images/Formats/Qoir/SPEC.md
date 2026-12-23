# QOIR (`.qoir`)

Nigel Tao's "Quite OK Image, Revised": QOI-style ops in independent 64×64 tiles, optionally LZ4
compressed, in a chunked container.

## Sources

- **Rung 1**: nigeltao/qoir (Apache-2.0), commit `ce7b583`. `doc/qoir_file_format.md` is the
  normative description; the tile op decoder/encoder, the colour hash with its `dists` table and
  the un-premultiply rule are converted from `src/qoir.h`; the lossiness tables are copied
  verbatim from the document's appendix (checked equal to `qoir.h`'s 256-entry tables). See
  `THIRD-PARTY-NOTICE.Qoir.txt`.
- Oracle: `qoirconv` built from the same commit.

## Layout

A sequence of chunks, each a 4-byte type and an 8-byte little-endian payload length:

- `QOIR` first, payload ≥ 8 bytes: `u24 width`, 4-bit pixel format (1 BGRX, 2 BGRA, 3 BGRA
  premultiplied), 4 reserved bits, `u24 height`, 3-bit lossiness 0..7, 5 reserved bits; any
  further bytes ignored.
- Exactly one `QPIX`: the tiles, row by row. Each tile: `u24 length`, `u8 format` (0 literals,
  1 ops, 2 LZ4 literals, 3 LZ4 ops), then `length` bytes that must decode to exactly
  `4 × tile width × tile height` bytes.
- Optional `CICP`/`ICCP` before `QPIX`, `EXIF`/`XMP ` after it; others ignored.
- `QEND`, empty, last.

Ops: `INDEX`, `BGR2`, `LUMA`, `BGR7`, `RUNS`, `RUNL`, `BGRA2`, `BGRA4`, `BGRA8`, `BGR8`, `A8`
exactly as the document lists them; the 64-entry colour cache is filled round-robin by delta ops.
With lossiness `l > 0` each channel byte `v` becomes `table[l][v & (0xFF >> l)]`.

## Detection and refusals

Detected by `QOIR` at offset 0. Refused: a missing, repeated or misplaced critical chunk;
chunk lengths past the end or above `0x7FFF_FFFF_FFFF_FFFF`; pixel formats other than 1..3;
tile formats other than 0..3; an encoded tile length above 16384 (the document's limit; the
reference decoder is laxer here); LZ4 output above 16384 bytes (the reference decoder's buffer);
a tile that does not decode to exactly its pixels or does not consume exactly its bytes; a
`QPIX` with bytes left over; a non-empty `QPIX` for an empty picture; a picture whose tile count
the `QPIX` payload cannot hold (checked before allocating, 5 bytes per tile minimum).

## Mapping to `RawImage`

`Rgba32`, after the lossiness tables; premultiplied pixels are un-premultiplied with `qoir.h`'s
`((c × 0xFFFF × 0x101) / (a × 0x101)) >> 8` (alpha 0 gives black); BGRX gets alpha 255. ICC,
EXIF and XMP go to the image metadata; CICP is kept on the file model.

## Writing

Lossless; BGRX for opaque pictures, non-premultiplied BGRA otherwise; each tile as ops or, when
smaller, literals. LZ4 tiles are never written (the format does not require them). A file
model with a lossiness value writes the stored `v >> lossiness` values so it reads back the same.

## Verified

- The 13 files of qoir's `test/data` decode to the same RGBA as `qoirconv` (SHA-256 committed;
  test runs with `QOIR_CORPUS`).
- Six synthetic files written by `qoirconv` (LZ4 ops, LZ4 literals, plain ops, BGRX, lossiness 1,
  3 and 6 with dithering) are committed with `qoirconv`'s decode hashes.
- `qoirconv` decodes everything this writer writes to the original pixels (test with `QOIRCONV`).

## Divergence from qoirconv

`qoirconv` turns an opaque pixel of a premultiplied file into RGBA without swapping blue and red
(`qoir_private_swizzle__bgrn__rgbp` copies alpha-255 pixels through unchanged). This reader follows
the format document, so such pixels differ from `qoirconv`'s PNG; the writer never produces
premultiplied files.

## Not verified

- Tile formats with the high bit set (reserved, refused) and pixel formats a future version may add.
