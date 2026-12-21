# GTX / GFD — Wii U GX2 texture file

## Layout (big-endian)

File header, 0x20 bytes: `Gfx2`, header size (0x20), major version, minor version, GPU version
(2), align mode, two reserved words.

Then blocks, each with a 0x20-byte header: `BLK{`, header size (0x20), major, minor, type, data
size, id, type index; the payload follows. Types: 1 end of file, 2 padding, and for textures
0x0B surface, 0x0C image data, 0x0D mip data in version 6.1+ and 7.x (0x0A, 0x0B, 0x0C in
version 6.0). Other blocks (shaders, user data) are skipped by their sizes.

A surface block holds a GX2Texture: 16 words of GX2Surface (dimension, width, height, depth,
mip count, format, AA mode, use, image size, image pointer, mip size, mip pointer, tile mode,
swizzle, alignment, pitch), 13 mip offsets, view first mip / mip count / first slice / slice
count, 4 component-selector bytes and 5 texture registers (0x9C bytes). Mip level 1 starts the
mip data; level n > 1 starts at mip offset n-1 and ends at the next offset or the data's end.

## Mapping

Every slice of every surface's base level is one image (cube faces and array slices count
separately). `GtxFile.DecodeLevel` decodes any mip of any slice and `UntileLevel` returns the
linear elements. Decoding goes through ../Gx2 (tiling, texel formats, component selectors).

## Read-only

The issue scopes GTX as read-only. A writer would need encoders for the block formats GX2
textures mostly use and a choice of tile mode and swizzle the console accepts.

### Writer reference layout

GTX Extractor 5.4 at [revision b3c79c1](https://github.com/aboood40091/GTX-Extractor/tree/b3c79c189c19e5e627b82fec6e121750e0ce84e4)
generated five 17 × 9 RGBA8 sRGB textures with `-SRGB 1 -swizzle 5`. Their GFD
version is 7.1, GPU version is 2, align mode is 1 and surface format is `0x41a`.
Each surface is followed by a type 2 padding block and a type `0x0c` image block.
Padding contents are zero and the image block **payload** begins at the surface's
declared alignment. Tile mode 16 still has an empty padding block. One type 1
block terminates the complete file.

| Tile mode | Pitch | Alignment | Swizzle word | Image payload offset | Image bytes |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 64 | 256 | `0x00000500` | `0x0200` | 2304 |
| 2 | 24 | 256 | `0x00000500` | `0x0200` | 1536 |
| 4 | 32 | 2048 | `0x000d0500` | `0x0800` | 2048 |
| 8 | 32 | 2048 | `0x000d0500` | `0x0800` | 2048 |
| 16 | 17 | 1 | `0x00000500` | `0x011c` | 612 |

The same tool generated a combined 17 × 9 and 64 × 32 RGBA8 UNORM file with
`-multi 2 -tileMode 4 -swizzle 3`. The two surface/pad/image groups appear in
source order. Both surfaces use swizzle word `0x000d0300`, and their image
payloads start at `0x0800` and `0x1800`. The block ID and type index are zero
even in the second group. Conversion back to DDS reproduced every RGBA pixel in
all seven image comparisons. These vectors cover 2D single-mip layout. Other
surface types and version dialects need corresponding external writer vectors.

## Refused

Versions other than 6.x/7.x, GPU version other than 2, blocks running past the file, image
blocks without a surface, surfaces without image data, sides outside 1..8192, depth outside
1..2048, more than 14 mip levels, undefined dimension or tile mode; at decode time
multisampled surfaces and unsupported formats (by name), and levels shorter than addrlib's size.

## Sources

* Layout: GTX-Extractor 5.4 by AboodXD (GPL-3.0, rung 2) — layout facts and block numbers only,
  nothing copied. No licence-compatible GTX parser was found.
* Oracle: GTX-Extractor 5.4 converted DDS files of synthetic gradients (RGBA8 in tile modes 1, 2
  and 4 with swizzles 0 and 5, BC1, BC3 in modes 4 and 16, a 7-level BC3 and RGBA8 chain) into
  the committed GTX fixtures. Decoding gives the source pixels / DDS blocks exactly.

## Unverified

No real game files were available; version 6.0 block numbering is taken from the sources.
