# PaintTool SAI 2 document (`.sai2`)

Issue #1043. Read and write. The documents of version 1 are another format, see [`../Sai/SPEC.md`](../Sai/SPEC.md).

The maker, Systemax, has published nothing about its files. Everything here comes from the sources below and from what three
real documents say; what these did not settle is listed at the end.

## Sources

- **Rung 1:** [mishiki/sai2-parser](https://github.com/mishiki/sai2-parser) (MIT, commit `6671463e`) for chunks, layers and packed pixels, and
  [Wunkolo/libsai](https://github.com/Wunkolo/libsai) (MIT, commit `f07ee887`) for the thumbnail; see the notices beside this file.
- **Rung 4:** [Photopea's description](https://github.com/photopea/SAI2-specification) of header and chunks, and
  [GrazySAI's](https://github.com/grazyping/GrazySAI/blob/main/docs/03-sai2-format.md) (MIT) of the flags, kinds and thumbnail sizes.
- **Repository code:** `FileFormat.Jpeg` for the thumbnail.

## File

```mermaid
flowchart LR
  header[header, 64 bytes] --> list["list of chunks: tag, number, offset"]
  list --> thum["thum: small picture"]
  list --> intg["intg: finished picture"]
  list --> layr["layr: one for each layer, topmost first"] --> lpix["lpix: its pixels, same number"]
  layr --> others["mpix, liwk, shap, text …"]
```

Everything is little-endian.

| Offset | Size | Header |
|---:|---:|---|
| 0 | 16 | `SAI-CANVAS-TYPE0` |
| 16 | 4 | flags; the lower bits of the second byte are 0 for a clear canvas and 1 for an opaque one |
| 20, 24 | 4 each | width, height |
| 28 | 4 | dots a centimetre, 16.16 |
| 32 | 4 | number of chunks |
| 36 | 4 | number of the current layer |
| 40 | 16 | 0 |
| 56 | 4 | `0xFF808080`, the colour of the canvas |
| 60 | 4 | `norm` |

Each chunk in the list has a tag of 4 bytes, a `u32` number and a `u64` offset. A chunk ends where the next begins; sizes are multiples of four.

## Packed numbers

Both kinds of pixels are stored as differences to a guess, `left + above - above left` limited to 0…full, with 0 outside of the
tile, block or row. Bits are taken from the lowest of a byte to the highest. A difference begins with `n` zeros, a one and a bit `b`, which make the code
`c = 2n + b`:

| Code | Then | Meaning |
|---|---|---|
| 0 | | 0 |
| 1…14 | `c` bits `m`, lowest first, and a sign | ±(2^c + m − 1) |
| 15 | 7 bits `m` | `m + 8` zeros |

The application writes runs from 8 to 134 zeros.

## Finished picture (`intg`)

`dpcm`, a `u32` size for each tile of 256 by 256 pixels, then the tiles row by row. A tile begins with `FF` and its column; behind each row
of tiles are `FF` and the number of columns. Each row of pixels is packed on its own and begins at a byte: all of blue, then green, red and,
on a clear canvas, opacity, 8 bits each and not premultiplied. The size includes the mark of the tile.

## Layers (`layr`)

| Offset | Size | Meaning |
|---:|---:|---|
| 0, 4 | 4 each | `layr`, number |
| 16 | 4 | kind: `norm` raster, `fold` folder, `text`, `shap` shape, `liwk` linework, `pers` and `grid` perspective |
| 28, 32 | 4 each | first column and row of its blocks on the canvas, signed |
| 36, 40 | 4 each | columns and rows of blocks |
| 44 | 4 | blend mode |
| 48 | 4 | opacity in percent |
| 52 | 1 | how many folders it is in |
| 53 | 1 | bit 0: opacity kept |
| 54 | 1 | bit 0: visible |
| 55 | 1 | bit 0: clipped |
| 56 | | fields: tag, `u32` size, bytes; ended by 0. `name` is a `u16` length and UTF-16, `lmsk` belongs to a mask |

A folder comes before its members. Blend modes: `norm`, `pass`, `mult`, `scrn`, `over`, `sub `, `add `, `sbad`, `burn`, `ddge`, `bndg`, `dark`,
`litn`, `drkc`, `litc`, `cbrn`, `lbrn`, `cddg`, `lddg`, `slit`, `hlit`, `ilit`, `vlit`, `llit`, `plit`, `hmix`, `diff`, `excl`, `fsub`, `fdiv`, `hue `, `sat `, `col `,
`lum `.

**Pixels (`lpix`):** `dpcm`, a `u32` size for each row of blocks, then the rows. Blocks have 32 by 32 pixels of blue, green, red and opacity,
premultiplied; `0x4000` is full. Each record begins with `FF` and a byte: the kind in the upper four bits, the lower four of the block's column on
the canvas below.

| Kind | Then |
|---:|---|
| 0 | `u16`: so many blocks and one more have nothing |
| 5 | four `u16`: one colour |
| 10 | `u16` size, the packed block: all of blue, then green, red and opacity |
| 15 | end of the row |

A layer without any pixels has a grid of 0 by 0 and four bytes of 0.

## Small picture (`thum`)

`u32` width and height, `jssf`, `u16` width, height and channels, a quantisation table of 64 bytes for brightness and one for colour, in
zigzag order. Then, for each row of 8 pixels, a `u16` size and baseline JPEG data without subsampling, with the tables of ITU-T T.81
annex K; prediction begins anew in each row. A size of `0x8000` or more has its upper half first, with the highest bit set. The canvas is
halved until its longer edge is below 512, rounded up; a canvas that is so itself has no small picture.

## Reader

`ToRawImage` gives the finished picture, so it does not matter which layers a document has. `Draw` gives one raster layer.

- `InvalidDataException`: another signature, a canvas beyond 2^27 pixels, chunks that are out of order, damaged pixels, no finished picture, or one
  too short for its canvas.
- `NotSupportedException`: `Draw` of a layer that has no pixels.

## Writer

A small picture for large canvases, the finished picture and one raster layer. The canvas is opaque if the picture is. Every picture comes back exactly,
but for the colours of pixels that are fully clear. A document that was read is written as it was.

## Not settled by a sample

- the finished picture on a clear canvas: that its colours are not premultiplied is what every other program assumes
- folders, clipped layers, masks and most blend modes: as the sources say
- `ver1` and other tags at the end of the header, and `raw` pixels, which are refused
- whether PaintTool SAI opens what is written here
