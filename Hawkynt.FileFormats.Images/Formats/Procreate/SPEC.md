# Procreate document (`.procreate`)

Issue #1044. Read and write.

Procreate's maker has published nothing about its files. Everything here comes from the sources below and from what five
real documents say; what no sample settled is listed at the end.

## Sources

- **Rung 1:** [Silicate](https://github.com/Avarel/silicate) (MIT, commit `920d484c`) — parts, names of the archive, tiles,
  orientations and the first form of the blend modes; see `THIRD-PARTY-NOTICE.Silicate.txt`.
- **Rung 3:** Apple's page on `COMPRESSION_LZ4` for the chain of LZ4 blocks.
- **Repository code:** `FileFormat.Core.Lz4Block` for LZ4 blocks, `Lzo1x` for LZO1X.
- **Own findings:** each document holds the picture Procreate itself flattened. The blend modes were fitted to
  those, pixel by pixel; `Fixtures/BlendSamples.tsv` beside the tests keeps 100 pixels of each.

## Package

```mermaid
flowchart LR
  zip[ZIP] --> doc["Document.archive<br/>binary property list"]
  zip --> small["QuickLook/Thumbnail.png"]
  zip --> tiles["&lt;UUID of a layer&gt;/&lt;column&gt;~&lt;row&gt;.chunk or .lz4"]
  doc --> layers[unwrappedLayers, topmost first] --> tiles
  doc --> composite[composite: the flattened picture] --> tiles
```

`Document.archive` is an `NSKeyedArchiver` archive: `$objects` holds every object, a UID points to one by its index, 0 is
nothing, `$top.root` is the document.

| Key of the document | Meaning |
|---|---|
| `size` | text `{width, height}` of the canvas before it is turned |
| `tileSize` | edge of a tile, 256 in every sample |
| `orientation` | 1 as it is, 2 half a turn, 3 a quarter turn to the left, 4 to the right |
| `flippedHorizontally`, `flippedVertically` | mirrored before it is turned |
| `backgroundColor`, `backgroundHidden` | four `float32`, not premultiplied, and whether the ground is left out |
| `composite` | a layer with the flattened picture, ground included |
| `unwrappedLayers`, `layers` | the tree of layers and groups; the second has the groups taken apart |
| `name`, `authorName`, `SilicaDocumentArchiveDPIKey` | title, author, dots per inch |
| `colorProfile` | `SiColorProfileArchiveICCDataKey` and `…ICCNameKey` |

A `SilicaLayer` has `UUID`, `name`, `opacity`, `hidden`, `clipped`, `mask` (a layer of its own) and its blend mode in
`extendedBlend2`, else `extendedBlend`, else `blend`. A `SilicaGroup` has `children`, `opacity`, `isHidden`.

## Tiles

The canvas is cut from its **lowest** row up, and the first row of a tile is its lowest too. Tiles at the right and at the top
are only as large as the canvas needs. A pixel is red, green, blue, opacity, premultiplied; a mask has one byte a pixel. A
tile without paint is left out; where a mask has none it hides nothing.

- `.chunk`: one LZO1X stream.
- `.lz4`: `bv41`, `u32` unpacked, `u32` packed, an LZ4 block; or `bv4-`, `u32` length, bytes as they are; at the end `bv4$`.
  A block may refer to the 64 KiB before it.

## Flattening

`B` is what lies below and `S` the layer, premultiplied from 0 to 1, `b` and `s` their opacities. If nothing else is said, the
result is `S(1-b) + B(1-s) + s·b·f(B/b, S/s)` with opacity `s + b - s·b`, and `f` as in the PDF specification.

| Mode | Number | Mixing |
|---|---:|---|
| Normal, Multiply, Screen | 0, 1, 2 | as usual |
| Add | 3 | `min(1, S + B)`, opacity too |
| Lighten | 4 | `max(S, B)`, opacity too |
| Exclusion | 5 | `B + S - 2BS`, opacity `min(1, s + b)` |
| Difference, Linear Burn, Color Dodge, Color Burn | 6, 8, 9, 10 | as usual |
| Subtract | 7 | `S(1-b) + B - S·b`, limited only at the end |
| Overlay, Hard Light, Soft Light | 11, 12, 17 | as usual; Soft Light with the plain square root |
| Color, Luminosity | 13, 14 | brightness `0.299 r + 0.587 g + 0.114 b` |
| Hue, Saturation | 15, 16 | saturation scaled around the square root of the brightness, limited to 0…1, then the brightness set |
| Darken | 19 | `min(B, S + B(1-s))`, opacity `b` |
| Hard Mix | 20 | Vivid Light, at least a half becomes 1, in numbers of 16 bits |
| Vivid, Linear and Pin Light | 21, 22, 23 | as usual |
| Lighter Color, Darker Color | 24, 25 | the one of more or less brightness |
| Divide | 26 | `min(1, B / S)` |

A clipped layer is mixed with the layer below it, whose opacity stays.

## Reader

`ToRawImage` gives Procreate's own flattened picture, and lays the layers over each other only where a document has none.
`Flatten` always does the latter, `Draw` gives one layer.

- `InvalidDataException`: no `Document.archive`, an XML list, a canvas beyond 2^27 pixels, one beyond 2^24 pixels in a file with
  less than a byte for every 4096 of them, more than 65,536 layers, groups nested deeper than 32, a tile outside of the canvas or
  of the wrong length; `Flatten` also refuses layers that share their pixels.
- `NotSupportedException`: `Flatten` with a blend mode that is not in the table.

## Writer

One layer and the composite, LZO1X tiles, a thumbnail of at most 1024 dots, the picture's ICC profile or sRGB. The ground is
hidden if the picture is not opaque. Identifiers come from a hash of the picture, so that the same picture always makes the same
file. A document that was read is written as it was.

Opaque pictures come back exactly. Clear ones lose the colour bits that premultiplied bytes cannot hold.

## Not settled by a sample

- orientations 1 and 2, mirrored canvases, `bv4-` blocks: as Silicate and Apple say
- groups that are not opaque: mixed as a whole with what was there before
- clipped layers with a blend mode of their own or over a hidden layer, and clipped groups, which are drawn unclipped
- whether Procreate opens what is written here
