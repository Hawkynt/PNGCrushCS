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

## Writer

The image registry writes a lossless RGBA8 UNORM 2D surface in a version 7.1
file. The structured writer serializes all supplied GX2 texture surfaces and mip
levels with their declared 6.x or 7.x block numbering. It accepts GPU-native
tiled bytes, including precompressed blocks. For linear input, each level
consists of tightly packed texel or compressed-block rows in slice order. Use
the shared GX2 address calculation to tile these rows.

Write GPU version 2 and block version 1.0, with zero pointer words for file
payloads. For aligned files, precede both base and mip data with a padding
block. Include the two block headers when calculating how much padding puts
the next payload on the surface's alignment. In a multiple-surface file start
the next texture group immediately after the preceding texture's data.
Preserve the surface view, component selectors and GPU register words when a
texture is read and written again. Initialize those words from the surface
descriptor when creating a texture.

Given a registry write of a picture, detecting and decoding the result returns
the original RGBA pixels. Given texture blocks from an independent writer,
serializing the model emits the same surface descriptors, padding and pixel
data in the same dialect. Given linear level data exported by the independent
writer, tiling and writing it preserves every mip level's original elements.

The linear-level API accepts the single-sample color formats already supported
by the GX2 layout code. It aligns each mip level within the mip payload to that
level's own alignment. A structured write can also carry other formats using
their pre-tiled data and register words. It writes texture, padding and end
blocks. Shader and user-data blocks are outside the texture model.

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
* GX2 layout and register fields: [Cemu revision 2a7f632](https://github.com/cemu-project/Cemu/tree/2a7f632d26fb1e3d02a07d6a8055c1bb2a391c13)
  documents the Wii U alignment rules and Latte texture resource registers (MPL-2.0).
* Oracle: GTX-Extractor 5.4 converted DDS files of synthetic gradients (RGBA8 in tile modes 1, 2
  and 4 with swizzles 0 and 5, BC1, BC3 in modes 4 and 16, a 7-level BC3 and RGBA8 chain) into
  the committed GTX fixtures. Decoding gives the source pixels / DDS blocks exactly.
  The structured writer reproduces the reference texture-only files byte for byte.
  GTX Extractor 5.4 also recovered all 153 pixels from a managed 17 × 9 RGBA8 file
  with their original channels, including alpha.
* Dialect and tile-mode check: a 64 × 32 RGBA8 sRGB image with swizzle 5 was
  written in versions 6.0, 6.1 and 7.1. GTX Extractor recovered the exact pixels
  in 36 combinations, covering modes 1–6, 8–10, 12, 14 and 16 in each version.
  It reports unsupported depth for modes 7, 11, 13 and 15. The tiled pixels
  from those four version 7.1 files were independently deswizzled back to the
  exact source using [wiiu_swizzle 0.3.0](https://docs.rs/wiiu_swizzle/0.3.0/wiiu_swizzle/).

## Unverified

Original game assets, console hardware playback, multisampled surfaces and non-color
formats still need external fixtures.
