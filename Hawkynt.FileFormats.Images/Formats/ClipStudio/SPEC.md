# CLIP STUDIO PAINT document (`.clip`, `.lip`)

Issue #1041. Read and write. The maker has published no description; licences of converted code are in the
`THIRD-PARTY-NOTICE.*.txt` beside this file. Numbers are big endian unless said otherwise.

## Container

```mermaid
flowchart LR
  file["CSFCHUNK"] --> head[CHNKHead]
  file --> extra["CHNKExta, one for each piece of data"]
  file --> sql["CHNKSQLi: SQLite 3 database"]
  file --> foot[CHNKFoot]
  sql -- "BlockData = id" --> extra
```

| Part | Layout |
|---|---|
| File header | `CSFCHUNK`, `u64` length of the file, `u64` 24 |
| Chunk | 8 letters, `u64` length, body |
| `CHNKHead` | `u64` 256, `u64` offset of `CHNKSQLi`, `u64` 16, 16 bytes id of the file |
| `CHNKExta` | `u64` length of the id, the id (`extrnlid` and 32 hexadecimal digits), data |
| `CHNKSQLi` | the database |
| `CHNKFoot` | empty |

`ExternalChunk` in the database repeats id and offset of each `CHNKExta`. An id without a chunk is allowed: those pixels
have never been stored.

## Database

`NewDocument.sql` has the tables of a new document. The application also keeps a list of all columns (`ParamScheme`) and of
all tables with the highest number given out in each (`ElemScheme.MaxIndex`), and opens nothing without them. Rows name each other
by `MainId`; 0 is none.

| Table | Columns that matter |
|---|---|
| `Canvas` | `CanvasWidth`, `CanvasHeight`, `CanvasResolution` in dpi, `CanvasUnit` (0 pixel, 1 cm, 2 mm, 3 inch, 5 point), `CanvasRootFolder` |
| `CanvasPreview` | `ImageData`, a PNG of the flattened canvas with at most 2048 pixels an edge |
| `Layer` | see below; `LayerFirstChildIndex` and `LayerNextIndex` chain the layers of a folder, the lowest first |
| `Mipmap` → `MipmapInfo` | `BaseMipmapInfo`; then `ThisScale` in percent, `Offscreen`, `NextIndex` for the next half size |
| `Offscreen` | `Attribute`, `BlockData` |
| `VectorObjectList` | `LayerId` of layers that have lines |

### Layers

| `LayerType` or column | Kind |
|---|---|
| 256 | root folder |
| 1584 | paper: white, or the colour in `DrawColorMain*`; its stored pixels have no meaning |
| 800 | title and page number of a book, not drawn |
| 10016 | light table, not drawn |
| `LayerFolder` bit 0 | folder; with `ComicFrameLineMipmap` the frames of a comic |
| `TextLayerString` | text |
| `GradationFillInfo` | gradient or one colour |
| `FilterLayerInfo`, type bit 12 | correction |
| `FirstLayerObject` | 3D |
| `ResizableImageInfo` | picture put in |
| row in `VectorObjectList` | vector |
| type bit 0 | pixels |

- `LayerVisibility`: bit 0 visible, bit 1 mask in use. `LayerOpacity`: 0 to 256. `LayerClip`: clipped to the layer below.
- `LayerRenderMipmap` lies at `LayerOffset` + `LayerRenderOffscrOffset`, `LayerLayerMaskMipmap` at `LayerOffset` + `LayerMaskOffset` +
  `LayerMaskOffscrOffset`.
- Colours are three columns of 32 bits, of which the highest 8 count. With `DrawColorEnable` a layer goes from `DrawColorMain`
  (black) to `DrawColorSub` (white) by its brightness.

## Stored pixels

`Attribute`: `u32` 16, then the lengths of its three sections. A name is `u32` count and UTF-16.

| Section | Numbers (`u32`) |
|---|---|
| `Parameter` | width, height, columns, rows, order, 1, channels, bytes a pixel, offset, step and row of the colours, step and row of the opacity, offset, 256, 256, 8, 8, 0, 0 |
| `InitColor` | 20, whether a colour follows, value beyond the edges of a mask, 0, 4, then blue, green, red (highest byte) |
| `BlockSize` | 12, count, 4, length of each record |

Pixels are cut into squares of 256×256. `BlockData` is `u64` length of the rest, then for each square a record: `u32` length of
the record, `BlockDataBeginChunk`, `u32` index, unpacked size, 256, 256, whether data follows; if so `u32` length + 4, `u32` length in
**little** endian, a zlib stream; `BlockDataEndChunk`. Behind them stand the tables `BlockStatus` (1 each) and `BlockCheckSum`
(Adler-32 of the little endian length and the stream, 0 without data).

| Order | Square |
|---|---|
| `0x21`, 4 channels | opacity (65536 bytes), then blue, green, red, unused |
| `0x11`, 1 channel | opacity, then gray |
| `0x11`, 32 bytes a row | the same with one bit a pixel, highest first |
| `0x01`, 0 channels | mask |

A square without data has the colour of `InitColor`, else it is clear.

## Laying over each other

With straight colours `B` below and `S` above, opacities `b` and `s`: `S·s(1-b) + f(B, S)·s·b + B·b(1-s)`, opacity `s + b - s·b`.

| Mode | `LayerComposite` | `f` |
|---|---:|---|
| Normal, Darken, Multiply, Color Burn, Linear Burn, Subtract | 0–5 | as usual |
| Darker Color, Lighter Color | 6, 13 | by brightness in steps of 1/255; above wins a draw |
| Lighten, Screen, Color Dodge, Add | 7, 8, 9, 11 | as usual |
| Glow Dodge, Add Glow | 10, 12 | Color Dodge and Add of `S·s`, not mixed with `s` again |
| Overlay, Soft, Hard, Vivid, Linear, Pin Light | 14–19 | as in the PDF specification and Photoshop |
| Hard Mix | 20 | 1 if `B + S` > 255, or = 255 and `S` < 128 |
| Difference, Exclusion | 21, 22 | as usual |
| Hue, Saturation, Color, Brightness | 23–26 | PDF, brightness `0.3 r + 0.59 g + 0.11 b` |
| Pass Through | 30 | folders only: the layers inside lie on what is below the folder |
| Divide | 36 | `min(1, B / S)` |

A layer comes together with all that is clipped to it first; its opacity stays, and its mode counts for the result. What is clipped to
a hidden layer is hidden.

## Corrections

`FilterLayerInfo`: `u32` type, `u32` length, settings. Channels go from 0 to 255.

| Type | Settings | Effect |
|---:|---|---|
| 1 | `i32` brightness `b`, contrast `c` | `c` > 0: `(v + b - 127.5) / (1 - c/100) + 127.5`; else `(v - 127.5)(1 + c/100) + 127.5 + b` |
| 2 | 4 × five `u16`: black, middle, white, lowest, highest | levels: channel first, then all |
| 3 | 4 × (`u16` count, 32 points of `u16` x, y) | tone curves: channel first, then all; a quadratic B-spline whose ends are the first and last point |
| 4 | `i32` hue, saturation, value | value, then hue, then saturation |
| 5 | `u32` keep brightness, 9 × `i32`: shadows, middle, highlights of red, green, blue | colour balance |
| 6 | – | `255 - v` |
| 7 | `u32` `n` | `⌊⌊v·n/256⌋·255/(n-1)⌋` |
| 8 | `u32` `t` | white if `(306 r + 601 g + 117 b) >> 10` ≥ `t` |
| 9 | colours as in a gradient | gradient map by `0.299 r + 0.587 g + 0.114 b` |

## Gradients

`GradationFillInfo` has named sections. `GradationData`: `u32` length, header size, size of a colour, count, 16, then with a header
of at least 24 bytes `u32` mixing (0 values, 1 perceptual, 2 Oklab, 3 light) and brightening. A colour has four `u32` channels (highest 16 bits),
flags, `u32` place (32768 = end) and `u32` count of curve points, which follow all colours as pairs of `f64` if flag `0x10` is set. Without one the way
between two colours follows the curve through (0.25, 0.1) and (0.75, 0.9). A clear colour takes on its neighbour's.

`GradationSetting`: `u32` what is beyond the ends (0 last colour, 1 again, 2 mirrored, 3 nothing), `u32` 1 for a circle, at 12 `f64` its
diameter, at 36 four `f64` start and end. `GradationSettingAdd0001`: second `u32` 1 fills everything with the first colour.

## Effects, texts, pictures

- `LayerEffectInfo`, `EffectEdge`: `u32` on, `f64` width in pixels, three `u32` colour. A border counts in full up to width + 0.5 from the
  middle of a pixel and is gone at width + 1.5. `EffectApplyOpacity`: whether it follows the opacity.
- `TextLayerAttributes`, **little** endian: `i32` number, `i32` length, value. 42 is the rectangle, 45 the balloon, 50 the `Offscreen` with the drawn text.
  `TextLayerStringArray` and `TextLayerAttributesArray` hold further texts, each behind its `i32` length.
- `ResizableImageInfo`: `u32` width and height at 32, corners as pairs of `f64` at 120 (upper left, upper right, lower left, lower right).

## Reader

The picture is the stored preview if it has the size of the canvas or if a visible layer cannot be drawn, else `Flatten`.
`UndrawnLayers` names those that cannot: vector lines, 3D and comic frames without stored pixels, texts in balloons, animations, and the
effects tone, water edge and extracted line.

`InvalidDataException`: no `CSFCHUNK`, a damaged database, chunk or square, no canvas, one beyond 2^28 pixels or beyond 2^24 with less than a
byte for every 4096, a layer that is in the document twice, folders nested deeper than 256. A layer whose settings are damaged counts as
undrawn.

## Writer

The root folder and one layer of pixels in all sizes: each half of the one before, at least four, until an edge has at most 128. A
preview, and thumbnails marked as to be drawn. Clear pixels lose their colour, all others come back exactly. Ids come from a hash of the
picture, so the same picture always makes the same file. A document that was read is written as it was.

## Not verified

- whether CLIP STUDIO PAINT opens what is written here
- gradients that go on again or mirrored, light tables, moved pictures in perspective
- perceptual mixing and colour balance are approximations
- `.cmc`, a book of several documents, is a bare SQLite database without a picture and not read
