# Meta Raster Format (`.mrf`)

Issue #667. Read and write. A tiled raster of NASA's Jet Propulsion Laboratory and Esri.
Not the Monochrome Recursive Format of zgv, which has the same extension and starts with `MRF1`.

## Sources

- **Rung 1:** GDAL `frmts/mrf` (MIT; Caltech/JPL, BSD-3-Clause; Esri, Apache-2.0), LERC 1 (Apache-2.0), QB3 (Apache-2.0).
- NASA, [MRF user guide](https://github.com/nasa-gibs/mrf/blob/master/doc/MUG.md).

## Files

```mermaid
flowchart LR
  H[name.mrf<br>XML header] --> I[name.idx<br>place and size of every tile] --> D[data file<br>one packed tile after another]
```

- The header names other files with `DataFile` and `IndexFile`; both can state an `offset` to add to every place.
  Relative paths start at the header. Of a full path only the last part is used, beside the header.
- All three may be in one ustar archive, `name.mrf.tar`. The header is its first member.

| Compression | Data file | A tile is |
|---|---|---|
| `PNG` (default), `PPNG` | `.ppg` | PNG; `PPNG` with a palette |
| `JPEG` | `.pjg` | JPEG of 8 bits, or 12 for `UInt16` |
| `JPNG` | `.pjp` | JPEG without the alpha band where that is opaque, else PNG |
| `NONE` | `.til` | the samples |
| `DEFLATE` | `.pzp` | the samples, as zlib, gzip or bare deflate |
| `TIF` | `.ptf` | TIFF |
| `LERC` | `.lrc` | LERC 1, one blob a band, or LERC 2 |
| `ZSTD` | `.pzs` | the samples, filtered, as Zstandard |
| `QB3` | `.pq3` | QB3 |

## Header

Root `MRF_META`. Names are compared without regard to case.

| Element | Attributes or text | Without it |
|---|---|---|
| `Raster/Size` | `x`, `y`, `z` slices, `c` bands | `z` and `c` 1 |
| `Raster/PageSize` | `x`, `y`, `c`: 1 or all bands | 512 or the size if smaller, all bands |
| `Raster/Compression` | see above | `PNG` |
| `Raster/DataType` | `Byte`, `Int8`, `UInt16` … `Int64`, `Float32`, `Float64` | `Byte` |
| `Raster/NetByteOrder` | `TRUE`, `YES`, `ON`: big-endian. `NONE` and `DEFLATE` only | little-endian |
| `Raster/DataValues` | `NoData`, `min`, `max`: one number, or one a band | none |
| `Raster/Palette` | `Size`; `Entry` with `idx`, `c1`, `c2`, `c3`, `c4` | 256 entries; `c4` 255 |
| `Raster/Photometric` | `MULTISPECTRAL`: the bands are no colours | 2 and 4 bands end with alpha |
| `Raster/Quality` | 1 to 100 | 85 |
| `Rsets` | `model="uniform"`, `scale` | no overviews |
| `GeoTags/BoundingBox` | `minx`, `miny`, `maxx`, `maxy` | |
| `GeoTags/Projection` | well-known text | |
| `Options` | `name=value` or `name:value`, blanks between | |
| `CachedSource/Source` | the raster this one is a cache of | |

- Palette: an entry without `idx` follows the one before. Entries left out are a ramp between their neighbours.
- Options `DEFLATE` and `ZSTD`: every tile is packed once more. `RAWZ`: as bare deflate. A tile that does not unpack is taken as it is.

## Index

Entries of 16 bytes, big-endian: uint64 place, uint64 size.

- Entry number: `c + C · (x + X · (y + Y · z))`, with `C`, `X`, `Y` pages of bands, columns and rows.
- After the full size comes every overview with all its slices. Each is ⌈size ÷ scale⌉, down to one that fits a page.
- Size 0: an empty tile, filled with `NoData`, else 0. In a cache, place 0 and size 0: not fetched yet.
- Without an index file: tiles of `NONE` follow one another, and a raster of one tile is the whole data file.
- Every tile is a full page. What reaches beyond the raster is not shown.

## Tiles

- Samples lie band by band within a pixel, row after row.
- `ZSTD`, also as an option of `NONE`: the samples are sorted into planes, one for each byte of a pixel. Each byte is then stored
  as its difference from the one before.
- JPEG, segment APP3 that starts with `Zen` and a zero: a mask of the pixels that are zero in every band.
  - Nothing after the name: no pixel is zero.
  - Else run lengths: the first byte is the code. Code, 0: the code itself. Code, *n* from 4: the next byte *n* times.
    Code, *n* from 1 to 3: 256 · *n* times, plus 256 times another byte if *n* is 3, plus the next byte.
  - Unpacked: 8 bytes for 8 × 8 pixels, a byte a row, the leftmost pixel in the lowest bit.
  - Pixels not in the mask are 0. Samples of 0 in the others become 1.
- LERC: pixels marked invalid are `NoData`, else 0.

### LERC 1

Little-endian. `CntZImage `, int32 11, int32 8, int32 height, int32 width, float64 largest error.
Two parts follow, each with int32 rows of blocks, int32 columns of blocks, int32 bytes, float32 largest value.

- Mask: no blocks. 0 bytes: all pixels are as the largest value says, 0 or 1. Else runs: int16 *n*; *n* bytes, or one byte -*n* times.
  -32768 ends them. The first pixel is in the highest bit.
- Values: blocks of ⌊height ÷ rows⌋ × ⌊width ÷ columns⌋, with smaller ones at the end.

| Low 6 bits of the first byte | Block |
|---|---|
| 0 | float32 for each valid pixel |
| 1 | offset, then packed numbers: value = offset + number · 2 · largest error, at most the largest value |
| 2 | 0 |
| 3 | offset for every pixel |

- The top two bits say how the offset is stored: 0 float32, 1 int16, 2 int8.
- Packed numbers: a byte with their bits (low 6) and the width of the count (top 2: 0 uint32, 1 uint16, 2 uint8), the count, the
  numbers from the highest bit of little-endian 32-bit words. The last word has only the bytes it needs, its high ones.

### QB3

Little-endian: `QB3`, 0x80, uint16 width - 1, uint16 height - 1, uint8 bands - 1, uint8 type, uint8 mode. Then chunks of two letters,
uint16 size and content, up to `DT`, which has no size and is followed by the data.

| Chunk | Content |
|---|---|
| `QV` | the factor of all values, 1 to 4 bytes |
| `CB` | for each band the one that was subtracted from it |
| `SC` | 8 bytes, the order of the 16 pixels of a block |

- Types 0 to 7: `Byte`, `Int8`, `UInt16`, `Int16`, `UInt32`, `Int32`, `UInt64`, `Int64`.
- Modes 0 to 3: blocks in Z order. 4 to 8: along a Hilbert curve. 255: the samples as they are. Modes 2, 3, 6 and 7 also pack runs of zeros.

## As pictures

- One or three bands are one picture; two or four of `Byte` or `UInt16` are grey or colour with alpha.
- Other numbers of bands: the first three in colour if there are so many, then every band by itself.
- Slices follow one another, then the overviews.
- Pixels with `NoData` in every band are transparent.
- `Byte` and `UInt16` are shown as they are, others too if they are whole numbers from 0 to 65535, else spread between smallest and largest.

## Written

- To a name: the header, the index and the data file. Without one: the archive.
- 8 and 16 bits as `PNG`, with a palette as `PPNG`, all others as `DEFLATE`. On request all others but `QB3`.

## Refused

- JPEG tiles packed with Brunsli. GDAL's usual builds refuse them too.
- Tiles of a cache that were never fetched: they are only in the source.
- Pages of some of the bands: none are written, and no reader takes them.
