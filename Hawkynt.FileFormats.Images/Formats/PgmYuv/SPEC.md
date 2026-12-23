# PGMYUV (`.pgmyuv`)

Issue #575. Read and write. PGMYUV is FFmpeg's way of carrying a planar YUV 4:2:0 picture in a
binary PGM: one grey image whose upper two thirds are the luma plane and whose lower third holds
both chroma planes side by side, row by row.

## Provenance

- **Rung 1, converted:** FFmpeg `libavcodec/pnm.c`, `pnmdec.c` and `pnmenc.c` (LGPL-2.1-or-later):
  the header rules (`P5`, picture height = stated height x 2/3, even width), the plane layout, the
  depth chosen by maximum value and the rescale of deep samples. See `THIRD-PARTY-NOTICE.PgmYuv.txt`.
- **Oracle:** `ffmpeg` (n8.0) decoding its own `-f image2 -c:v pgmyuv` output (8-bit and
  `yuv420p16be`) to raw YUV. The Integration tests run it when it is installed.

## Layout

```
P5\n<W> <H*3/2>\n<maxval>\n        a standard PGM header (comments and any whitespace allowed)
H rows of W luma samples
H/2 rows of: W/2 U samples, then W/2 V samples
```

- Samples are one byte when maxval < 256, else two bytes big-endian, as in PGM.
- The stated height must be a multiple of 3 (stated height x 2 divisible by 3) and the width even;
  anything else is refused.

## Mapping to pictures

| maxval | Pixel format | Values |
|--------|--------------|--------|
| 1-255 | `Yuv420P8` | as stored |
| 256-511 | `Yuv420P9` | as stored |
| 512-1023 | `Yuv420P10` | as stored |
| 1024-65535 | `Yuv420P16` | `(v * f + 16384) >> 15` with `f = (65535 * 32768 + maxval / 2) / maxval`, FFmpeg's rescale |

The picture is tagged BT.601 limited range, which is what FFmpeg assumes for `pgmyuv`.
The writer keeps native `Yuv420P8/9/10/16` pictures exactly (maxval 255, 511, 1023 or 65535).
Anything else is converted to limited-range BT.601 YUV with 2 x 2 averaged chroma. Odd sizes are refused.

## Detection

The file is a valid PGM, so `MatchesSignature` never claims it. Netpbm claims every `P5` header.
A `.pgmyuv` file is opened by its extension, or by calling `PgmYuvReader` directly.

## Refused

- `P2` (ASCII) PGMYUV. FFmpeg's encoder never writes it.
- Interlaced field order. FFmpeg ignores it, and so does this reader.

## Unverified

- 9- and 10-bit files (maxval 511 and 1023) were not produced by FFmpeg here. They follow the same
  code path as 8- and 16-bit in `pnmdec.c`.
