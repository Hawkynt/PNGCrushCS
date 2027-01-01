# ECW

> Enhanced Compression Wavelet: what a file of version 1, 2 or 3 holds, and what this package makes of it.

A picture is a pyramid of stages. Each stage halves the sides, rounding up, and keeps for every band three subbands of
details; the coarsest also keeps the base. Subbands are cut into tiles, and each tile packs each subband on its own.

```mermaid
flowchart LR
  base[base] --> s0[stage 0] --> s1[stage 1] --> more[...] --> bands[bands] --> pixels[pixels]
  d0[details 0] --> s0
  d1[details 1] --> s1
```

BE and LE name the byte order; coordinates are 64-bit floating point.

## Versions 1 and 2

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 1 | `0x65` |
| 1 | 1 | version |
| 2 | 1 | 1 |
| 3 | 1 | colour model: 0 not stated, 1 grey, 2 YCbCr, 3 multiband, 4 RGB |
| 4 | 1 | number of stages |
| 5 | 1 | subbands, always 4 |
| 6 | 4 + 4 | width, height, BE |
| 14 | 2 | number of bands, BE |
| 16 | 2 | divisor of the quantisation steps, BE |
| 18 | 2 + 2 | width and height of a tile, BE |
| 22 | 2 | intended ratio of compression, BE; from here on version 2 only |
| 24 | 1 | unit: 1 metres, 2 degrees, 3 feet, 4 unknown |
| 25 | 8 + 8 | width and height of a pixel, LE |
| 41 | 8 + 8 | x and y of the top left corner, LE |
| 57 | 16 | datum, ended by 0 |
| 73 | 16 | projection, ended by 0; `epsg:` and a number, or a name such as `NUTM11` |

Then follow the stages, coarsest first: number (1 byte), width and height (4 bytes each, BE), and the quantisation step of
each band (4 bytes, BE). Then the directory of tiles: its length (4 bytes, BE), how it is packed (1 byte), and one 64-bit
offset (LE) for every tile and for the end of the last, counted from the end of the directory. Tiles are numbered stage by
stage, row by row. A tile without bytes holds zeros.

## Version 3

Boxes as in JPEG 2000: length (4 bytes, BE; 1 means that 8 bytes of length follow the type), type, content.

| Box | Content |
| --- | --- |
| `ecw ` | `0A 0D 87 0A 00 00 00 03`; the first box |
| `ftyp` | `ecw `, 3, `ecw `, `ECW3` |
| `ecwh` | the boxes `ihdr`, `bpcc` (depth of each band less one) and `cdef` (channels as in JPEG 2000; kind 1 is opacity) |
| `gtif` | length (4 bytes, BE), 0, then GeoTIFF tags: number (2 bytes, BE), length (4 bytes, BE), content, LE |
| `ecwc` | the stages as above, length of the table of tiles and one entry more (4 bytes, BE), how it is packed (1 byte), and for every tile its place in the file (8 bytes, LE) and length (4 bytes, LE) |
| `autf` | ratio reached (32-bit floating point, BE), length (1 byte) and date, length (4 bytes, BE) and company |
| `meta` | length (4 bytes, BE) and XML in UTF-8 |

`ihdr` holds two bytes 1, the colour model (1), height, width (4 each), number of bands (2), number of stages (1),
subbands (1), width and height of a tile (2 each), depth less one (1) and the intended ratio (2), all BE, and 21 bytes of
unknown meaning: all 0 but the third, which is 8.

## Tiles

A tile starts with the offsets of all its streams but the first (4 bytes each, BE), counted from the end of these offsets.
There is one stream for each subband, band by band. Its first byte says how it packs its coefficients, which are signed
16-bit numbers, row by row.

| Kind | Coefficients |
| ---: | --- |
| 1 | as they are, LE |
| 2 | words in a prefix code |
| 3 | arithmetic code, the low byte before the high |
| 4 | arithmetic code: high and low byte of a start value, then the signed difference to each coefficient from the one before |
| 5 | none; all are zero |
| 6 | words, LE |

**Words.** With `0x8000`, the lower 15 bits count zeros; with `0x4000`, the lower 14 bits are the magnitude of a negative
coefficient; otherwise the word is the coefficient.

**Prefix code.** The number of nodes (2 bytes, LE), the tree in pre-order, then the bits, lowest first; 0 takes the first
branch. A node is 0 for a branching; a leaf with `0x40` holds its word, bits 5 and 4 as bits 15 and 14 and the lower four as
they are; any other leaf is followed by its word (2 bytes, LE).

**Arithmetic code.** A range coder with 32-bit range, carry and a first byte that carries nothing, over 257 symbols, the
last of which ends the data. Frequencies add up to 4096, start even, and are renewed after 36, 72, ... and at last every
2000 symbols: each count is halved and made odd, and what is missing to 4096 is handed to the symbols as they occur.

## Pixels

A coefficient counts as often as the step of its stage and band says. With the base `L` and the details `V` (subband 1,
high from top to bottom), `H` (2, high from left to right) and `D` (3, both), each axis is put together by

- `x[2k] = low[k] - (high[k-1] + high[k]) / 2`
- `x[2k+1] = (low[k] + low[k+1]) / 2 + high[k]`

with the values at the ends repeated. All of it is computed in 32-bit floating point and rounded to even at the end. YCbCr
becomes RGB as in JPEG, without an offset in the colour differences. Opacity is shown as a mask: half and more is opaque.

The writer solves these equations for `low` and `high`, which takes three neighbouring values of `high` in each, so that
only the rounding to steps loses anything.

## Limits

- Refused by name: signed samples and more than 16 bits, a packed table of tiles in version 3, other than four subbands.
- Refused by name as well: pictures whose pixels do not fit one array of 2 GB.
- Samples with other than 8 bits are read as `bpcc` states them; no file with such samples was at hand.
- New files have version 2, with opacity version 3, and tiles of 64 x 64. Their sides are at least 2 pixels.
- ERDAS's programs pack no picture below 128 pixels.
