# Sony GIM (PSP / PS3 picture)

Issue #770. Read and write.

## Sources

- **Rung 1, converted:** PuyoTools (MIT, © 2020 Nick Woronekin),
  `PuyoTools.Core/Textures/Gim` — chunk tree, image/palette block header, every pixel and palette
  codec, the PSP swizzle, and the chunk layout the writer reproduces.
- **Rung 1, cross-check:** Scarlet (MIT) `ImageBinary.cs` — same PSP 16-byte × 8-row swizzle; its
  PSP DXT1/DXT3 block orders agree with PuyoTools.
- **Rung 2, layout only:** PPSSPP's `DXT5Block` structure (GPL-2.0) — used only to break the tie
  on the PSP DXT5 block order (see below). No code taken.
- Kuriimu2 and ReverseBox (GPL-3.0) were not needed.

## Layout

All multi-byte values follow the file's endianness: little for `MIG.00.1PSP\0`, big for
`.GIM1.00\0PS3`. Pixel data itself is read little-endian in both (as PuyoTools does).

```
0x00  12  signature, 4 bytes padding
0x10      chunk tree; every chunk:
      +0  u16 type    0x02 root, 0x03 picture, 0x04 image, 0x05 palette, 0xFF file info
      +4  u32 size    including children
      +8  u32 next    offset of the first child (containers) or = size (leaves)
      +12 u32 payload offset (16)
```

Containers (0x02, 0x03) hold children from `next` to `size`; chunks may come in any order and
unknown types are skipped. Each 0x03 picture yields one image: its first image block plus its
palette block. An image block found outside a picture is a picture by itself.

Image / palette block header (at chunk + payload offset, 0x40 bytes):

```
+0x04 u16 format   +0x06 u16 order (1 = PSP swizzle)   +0x08 u16 width   +0x0A u16 height
+0x0C u16 bpp      +0x0E u16 pitch alignment (bytes)   +0x10 u16 height alignment (rows)
+0x18 u32 index table offset; its first u32 is the offset of level 0 / frame 0 (0x40 in practice)
```

Stored stride = ⌈width × bpp / 8⌉ rounded up to the pitch alignment; stored rows = height rounded
up to the height alignment (DXT: also to whole 4-row blocks). Pixels are cropped to the visible
size after decoding. A palette block is one row of `width` entries; PuyoTools states 256 but
stores only the colours it used, so the reader takes the whole entries the block holds (as
PuyoTools does) and an index past them decodes as transparent black.

Formats (pixel and palette, channel bits counted from the bottom):

| Code | Format | Layout |
| --- | --- | --- |
| 0 | RGBA5650 | R 0–4, G 5–10, B 11–15 |
| 1 | RGBA5551 | R 0–4, G 5–9, B 10–14, A 15 |
| 2 | RGBA4444 | R 0–3, G 4–7, B 8–11, A 12–15 |
| 3 | RGBA8888 | bytes R, G, B, A |
| 4–7 | Index4/8/16/32 | 4-bit: left pixel in the low nibble; 16/32-bit little-endian |
| 8–10, 0x108–0x10A | DXT1/3/5 (and "Ext") | PSP block order, below |

Channels widen as `v × 255 / max` (truncating), matching PuyoTools exactly.

PSP DXT blocks differ from PC order: DXT1 stores the four index bytes before the two RGB565
endpoints; DXT3 stores that colour half first and the 8 alpha bytes after; DXT5 stores the colour
half, then the six alpha-index bytes, then the two alpha endpoints. PuyoTools reads DXT5 this way
and PPSSPP's block structure agrees; Scarlet's DXT5 reader puts the endpoints before the indices,
two sources against one. Blocks are reordered and handed to the shared `Bc1`–`Bc3` decoders.

The PSP swizzle (order = 1) stores the surface in 16-byte × 8-row blocks, blocks in rows; its pixel
width therefore depends on the bpp. It lives in `Codecs/ConsoleTextures/TextureSwizzle.cs`.

## Writer

`FromRawImage` writes one unswizzled RGBA8888 picture (lossless), pitch alignment 16, height
alignment 1. `GimWriter` serialises any `GimFile` model as PuyoTools lays it out: root → picture
(image block, palette block) → file-info chunk when any of its strings is set.

## Refused

- Swizzled DXT pictures (`NotSupportedException`): no source says how the swizzle meets DXT blocks.
- Unknown pixel/palette format codes.
- Truncated or inconsistent chunk trees, chunk sizes outside their parent, pixel or palette data
  larger than its block (`InvalidDataException`, checked before any allocation).

## Verification

- PuyoTools as oracle: the committed fixtures under the test folder were encoded by PuyoTools
  from a synthetic 12×10 picture in every pixel and palette format it can encode, swizzled and
  not, little- and big-endian; the expected `.rgba` files are PuyoTools' own decode of the same
  files. The tests require pixel-exact agreement.
- DXT: hand-built PSP blocks with known endpoints/indices (PuyoTools cannot encode DXT).

## Unverified

- No real game GIM file was available. Big-endian PS3 files are read with little-endian pixel
  data, as PuyoTools does; whether PS3 GIMs store 16/32-bit texels byte-swapped is not known.
- Only level 0 / frame 0 of each picture is decoded; further levels and frames are not exposed.
- The "Ext" DXT variants are decoded like the plain ones (PuyoTools does the same).
