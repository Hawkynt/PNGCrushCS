# PaintTool SAI document (`.sai`)

Issue #1043. Read and write. The documents of version 2 are described in [`../Sai2/SPEC.md`](../Sai2/SPEC.md).

The maker, Systemax, has published nothing about its files. Everything here comes from the sources below and from what 28 real
documents say; what no sample settled is listed at the end.

## Sources

- **Rung 1:** [lemonator32/libsai](https://github.com/lemonator32/libsai) (MIT, commit `7880cc88`) for the file system, layers and
  packing, and [Wunkolo/libsai](https://github.com/Wunkolo/libsai) (MIT, commit `f07ee887`) for the key and the names of the fields;
  see the notices beside this file.
- **Own findings:** the blend modes were fitted to pictures the application exported;
  `Fixtures/LayerStacks.tsv` beside the tests keeps some pixels of two.

## File system

```mermaid
flowchart LR
  table["block 0, 512, 1024 …<br/>table: checksum and next block of 512 blocks"] --> blocks[blocks of 4096 bytes]
  header["block 1<br/>header with the entry of the root"] --> root[root folder]
  root --> canvas["/canvas"]
  root --> laytbl["/laytbl"] --> layers["/layers/&lt;8 hex digits&gt;"]
  root --> subtbl["/subtbl"] --> sublayers["/sublayers/&lt;8 hex digits&gt;"]
  root --> thumbnail["/thumbnail"]
```

Everything is little-endian. A block is 1024 words of 32 bits. A table has two words for each of its blocks: the checksum (0 for a
free one) and the next block of the same file (0 at the end; for a free block the one after it). The first entry is the table's
own, with the next block `0x1000`.

- **Checksum:** `sum = rotl(sum, 1) ^ word` over the plain words, beginning with 0, then the lowest bit set. That of a table leaves out
  its first word.
- **Cipher:** `mix(s)` is the sum of the four entries of the 256-word key that the bytes of `s` choose. `s` begins as the
  number of the block for a table and as the checksum for all others, and is then the last enciphered word.
  Table: `plain = rotl(cipher ^ s ^ mix(s), 16)`. Others: `plain = cipher - (s ^ mix(s))`.
- **Header:** two words without a meaning, `VFS-0001`, the next free block, the number of blocks the tables have room for, the number
  of used blocks, and at `0x40` the entry of the root. With `VFS-0000` only every eighth table is enciphered.

An entry of a folder has 64 bytes:

| Offset | Size | Meaning |
|---:|---:|---|
| 0 | 4 | `0x80000000`, or 0 for a free entry |
| 4 | 32 | name, ended by 0 |
| `0x26` | 1 | `0x10` folder, `0x80` file |
| `0x28` | 4 | first block |
| `0x2C` | 4 | size in bytes |
| `0x30` | 8 | time, in 100 ns since 1601 |

A first block is a document's if, deciphered, its second word is `0x1000`, the fourth is 2, and both checksums are odd. 16 bytes are enough for
that.

## Canvas and layers

Tags are written backwards (`oser` for `reso`). Fields are a tag, a `u32` size and that many bytes; a tag of 0 ends them.

`/canvas`: `u32` version `0x10`, width, height, then fields.

| Field | Meaning |
|---|---|
| `reso` | resolution in 16.16, `u16` unit of sizes, `u16` unit of the resolution: 0 dots an inch, 1 dots a centimetre |
| `lyid`, `layr` | numbers of the current layers |

`/laytbl` and `/subtbl`: `u32` count, then for each layer `u32` number, `u16` kind, `u16` rows of tiles; the lowest layer first.

A layer: `u32` kind, `u32` number, `i32` x, `i32` y, `u32` width, `u32` height, `u32` 0, then bytes for opacity in percent, visible,
opacity kept, clipped and 0, the tag of the blend mode, fields, tiles.

| Kind | | Field | Meaning |
|---:|---|---|---|
| 3 | raster | `name` | 256 bytes, code page 932 |
| 5 | linework | `pfid` | the set it is in |
| 6 | mask | `plid` | the layer a mask belongs to |
| 8 | set | `texn`, `texp` | name of a paper texture; `u16` size and `u8` strength in percent |
| 4, 7 | one channel, use unknown | `peff` | fringe: `u8` on, opacity, width |

The first pixel of a layer lies at (x − 8, y − 8) of the canvas, so that one that was not moved has a border of 8 pixels. Its size is
that of the canvas and both borders, rounded up to 32.

**Tiles** have 32 by 32 pixels. A byte for each tells whether it is there, row by row; then come the tiles. A raster tile has eight
planes: the upper bytes of blue, green, red and opacity, then the lower ones. A mask has the lower bytes, then the upper
ones. Each plane is a `u16` size and that many bytes of PackBits; a run begins with two equal bytes, is at most 128 long, and nothing
goes beyond a plane. Values have 14 bits, moved up by two, so that `0xFFFC` is full. Colours are premultiplied.

`/thumbnail`: `u32` width, `u32` height, `BM32`, then blue, green, red and 255 for each pixel, on white. It is 1/2, 1/4, 1/8 or 1/16 of the
canvas.

## Flattening

`B` is what lies below, opaque, `S` the layer, premultiplied with its opacity `s`. All go from 0 to 1.

| Mode | Tag | Mixing |
|---|---|---|
| Normal | `norm` | `S + B(1-s)` |
| Multiply | `mul ` | `S·B + B(1-s)` |
| Screen | `scrn` | `S + B - S·B` |
| Overlay | `over` | multiplied where `B` is below a half, else screened |
| Luminosity | `add ` | `min(1, B + S)` |
| Shade | `sub ` | `max(0, B + S - s)` |
| Lumi & Shade | `adsb` | `B + 2S - s`, limited to 0…1 |
| Binary Color | `cbin` | not known |
| Pass Through | `pass` | sets only: the members are mixed with what is below the set |

Below the lowest layer there is white. A clipped layer is mixed with the next one below that is not clipped, whose opacity stays. An
exported picture has the upper 8 of the 14 bits.

## Reader

`ToRawImage` lays the layers over each other. Where nothing lies below, a pixel becomes the one that looks right on white.
`Draw` gives one layer, `Thumbnail` the small picture.

- `InvalidDataException`: a wrong checksum, blocks or files that are not there, a canvas beyond 2^27 pixels, or beyond 2^24 in
  a file with less than a byte for every 4096 of them, layers that are missing, listed twice or in no set the document has, damaged tiles.
- `NotSupportedException`: another version of the canvas; `ToRawImage` also if a visible layer has strokes, a mask, a paper
  texture, a fringe or a mode that is not known. The message names the layer. `Flatten` leaves such layers out, `UndrawnLayers` lists them.

## Writer

One raster layer, a thumbnail of at least 97 pixels along its longer edge where the picture is that large, fixed times, so
that the same picture always makes the same file. Pixels with an opacity of 5 or more come back exactly, others are at most 2 off.
A document that was read is written as it was.

## Not settled by a sample

- masks, linework, textures, fringes, Binary Color, Pass Through and `VFS-0000`: none of the documents has any
- how exactly the application makes its thumbnail
- whether PaintTool SAI opens what is written here
