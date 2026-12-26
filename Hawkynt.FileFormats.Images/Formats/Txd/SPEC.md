# RenderWare Texture Dictionary (TXD)

Issue #749. Read and write. PC (D3D8, D3D9), Xbox, PS2 and GameCube native textures are decoded.

## Sources

- **Rung 1:** librw (MIT, aap) — `src/texture.cpp` (`TexDictionary::streamRead`),
  `src/d3d/d3d8.cpp`, `src/d3d/d3d9.cpp`, `src/d3d/xbox.cpp` (`readNativeTexture`, `unswizzle`,
  level sizes), `src/d3d/d3d.cpp` (`rasterToImage`), `src/d3d/rwxbox.h` (Xbox D3DFMT codes),
  `src/rwbase.h` (platform ids, chunk ids), `src/ps2/ps2raster.cpp` (`readNativeTexture`,
  `writeNativeTexture`, `transferMinSize`, the swizzle flags of `rasterCreateTexture`, `swizzle`,
  `unswizzleRaster`, `convertCSM1_32`, `rasterToImage`), `src/raster.cpp` (`expandPal4`,
  `copyPal8`, 1555 conversions), `src/base.cpp` (`libraryIDUnpackVersion`). Converted; see
  THIRD-PARTY-NOTICE.Txd.txt.
- **Rung 1 (oracle):** FFmpeg's `libavcodec/txd.c` (LGPL-2.1) decodes D3D8/D3D9 8888, PAL8 and
  DXT1/3; used as oracle only, nothing converted.
- The Xbox Z-order unswizzle reuses `Formats/XboxXpr/XboxSwizzle` (already in the repository).
- **Rung 2 (GameCube, spec only):** Magic.TXD's rwlib (`vendor/rwlib/src/txdread.gc.cpp`,
  `txdread.gc.hxx`: `textureMetaHeaderStructGeneric35`, `getGCPaletteSize`, the level loop) and
  NukkoroRecomp's `tools/assets/txd_extract.py` notes carry no licence for their own code; the
  header layout and the palette/level order below were derived from them and confirmed on real
  dictionaries, and the implementation is clean-room. GX texels and palettes are decoded by the
  repository's `GxTextureCodec` (shared with TPL/BTI).

## Layout (little-endian)

Every chunk is `u32 type, u32 size, u32 library stamp` followed by `size` bytes.

```
0x16 TextureDictionary
  0x01 Struct: u16 texture count, u16 device id (0 unknown, 1 D3D8, 2 D3D9, 3 GameCube, 6 PS2, 8 Xbox)
  0x15 TextureNative × count
    0x01 Struct (platform-specific, below)
    0x03 Extension
  0x03 Extension
```

Native-texture struct, common head: `u32 platform` (8 D3D8, 9 D3D9, 5 Xbox, 4 or FOURCC `PS2\0`
PS2), `u32 filter/addressing`, `char name[32]`, `char mask[32]`, `u32 raster format` (pixel layout
in bits 8–11: C1555 0x100, C565 0x200, C4444 0x300, LUM8 0x400, C8888 0x500, C888 0x600,
C555 0xA00; flags AUTOMIPMAP 0x1000, PAL8 0x2000, PAL4 0x4000, MIPMAP 0x8000).

| Platform | Then |
| --- | --- |
| D3D9 | `u32 D3D format` (FOURCC for DXT), `u16 w, u16 h, u8 depth, u8 levels, u8 type, u8 flags` (1 alpha, 2 cube, 4 auto-mipmap, 8 compressed) |
| D3D8 | `u32 has alpha`, `u16 w, u16 h, u8 depth, u8 levels, u8 type, u8 DXT number` (0 none, 1, 3, 5) |
| Xbox | `u16 has alpha, u16 cube`, `u16 w, u16 h, u8 depth, u8 levels, u8 type, u8 D3DFMT` (0x0C DXT1, 0x0E DXT2/3, 0x0F DXT4/5), `u32 total texel bytes` |

Then the palette (PAL8: 256, PAL4: 32 entries of four bytes; RGBA on D3D, BGRA on the Xbox), then
on D3D `levels × (u32 size, bytes)`, on the Xbox one block of `total` bytes holding all levels.

Texels are D3D layouts with blue in the low bits: C8888 stored B, G, R, A; C888 B, G, R, X (depth
32) or B, G, R (depth 24); 16-bit formats little-endian. Xbox texels (not DXT) are swizzled in the
NV2A Z order, power-of-two sizes. DXT1 alpha is dropped when the raster says C565 (D3D) or the
alpha flag is clear (Xbox), as librw does. PAL4 on D3D keeps one index per byte; a level of half
the size is read as two indices per byte, low nibble first.

### PS2 native textures

```
0x15 TextureNative
  0x01 Struct (8 bytes): FOURCC "PS2\0", u32 filter/addressing
  0x02 String: name (zero-terminated, padded to 4)
  0x02 String: mask
  0x01 Struct
    0x01 Struct (64 bytes): i32 width, height, depth; u16 raster format | type; i16 version;
         u64 TEX0; u32 palette offset; u32 TEX1 low (mip count − 1 in bits 2+); u64 MIPTBP1, MIPTBP2;
         u32 pixel size, palette size, total GS size, mipmap K/L
    0x01 Struct: pixel block (pixel size bytes, every level), then palette block (palette size)
  0x03 Extension
```

Version 2 or more ("new style"): every level and the palette start with a 0x50-byte GIF packet;
the top level's texels follow the first packet, the palette entries the packet at the start of the
palette block. Version 1: raw texels then the palette. PSMT8 (PAL8) levels are swizzled in new-style
and version-1 rasters; PSMT4 (PAL4) levels only in new-style rasters whose raster struct chunk
stamp unpacks to a library version above 3.1.0.0; version 0 swizzles nothing. A swizzled level is
read four rows at a time with librw's `swizzle(x, y, log2 width)`; rows are at least 16 × 4
(PSMT8) or 32 × 4 (PSMT4) texels when swizzled, otherwise 8 texels wide. 4-bit indices pack two a
byte, low nibble first. 256-entry palettes are in the GS's CSM1 order (index bits 3 and 4
swapped). Colours: 32-bit R, G, B, A with alpha 0x80 opaque (scaled by 255/128, clamped at 255 where
librw wraps); C888 opaque; 16-bit R in bits 0–4, G 5–9, B 10–14, alpha bit 15 (C555 opaque), each
5-bit channel scaled by 255/31 as librw does. Direct-colour levels are read row after row at the
texture's width. Only the top level is decoded.

The writer rebuilds a PS2 texture's chunks around its raster struct and pixel block as read, the
way `ps2::writeNativeTexture` lays them out; it does not make PS2 textures from pictures.

Each texture is one image (`ImageCount` = texture count); `ToRawImage(file, i)` decodes texture
*i*'s largest level to RGBA32.

### GameCube native textures

Platform 6, and unlike every other struct the whole body is **big-endian**. RenderWare 3.3.0.3 and
later (the library stamp of the struct chunk):

```
+0   u32 platform (6)           +4  u32 filter/addressing    +8 u32 x4 GX register words (0,1,1,0 seen)
+24  char name[32]              +56 char mask[32]            +88 u32 raster format flags
+92  u16 width, u16 height      +96 u8 depth, u8 level count, u8 GX texture format, u8 GX palette format
+100 u32 has alpha              +104 palette: 16 (C4) or 256 (C8) big-endian entries; absent otherwise
     u32 texel bytes            then the levels, each a GX surface padded to whole blocks
```

The GX palette format is 0 IA8, 1 RGB565, 2 RGB5A3, 0xFF none. The texel length follows the
palette, so its offset is 104, 136 (C4) or 616 (C8). The model keeps the body verbatim (the writer
writes it back unchanged) and copies name, mask, size, depth, level count, has-alpha
(`FormatOrAlpha`) and the GX format (`Compression`) into the texture for listing.

## Writer

`TxdWriter` serialises the model: D3D8/D3D9/Xbox structs are rebuilt from the fields, other
platforms keep the struct body they were read with. `FromRawImage` builds a dictionary of one D3D9
A8R8G8B8 texture (lossless), library stamp 0x1803FFFF (3.6.0.3, as GTA San Andreas writes).

## Detection

No magic bytes of its own: `MatchesSignature` requires chunk type 0x16, a first child of type 1
with size 4 and the same library stamp as the dictionary. A RenderWare model (`.dff`, clump 0x10)
is not taken.

## Refused

- `NotSupportedException`: GameCube structs older than 3.3.0.3 (other header layouts), GameCube
  C14X2 and unknown GX formats, any other platform (including platform number 4 without
  the PS2 FOURCC), PS2 raster formats other than PAL4/PAL8 (C8888 or C1555 palettes), C8888, C888,
  C1555 and C555, D3D9 compressed formats other than DXT1–5, raster formats outside the list above.
- `InvalidDataException`: truncated chunks, levels or palettes; a texture count the file cannot
  hold; levels shorter than the texture's size; more than 2^28 pixels.

## Verification

Five TXDs from the FFmpeg sample archive (`samples.mplayerhq.hu/game-formats/txd`: `fronten1`,
`fronten2`, `misc`, `outro`, `particle`; 67 textures, D3D8 and D3D9) were decoded and compared with
FFmpeg 7's `txd` decoder (raw RGBA output). D3D8 PAL8 and D3D9 8888/888 match exactly; D3D8/D3D9
DXT1 and DXT3 differ by at most 2 per channel, which is FFmpeg's own colour interpolation rounding.
(FFmpeg reads the 8888 levels four bytes early, from the level-size field, and labels the stored
BGRA as RGBA; both were allowed for.) The files are commercial game data and are not committed; the
tests use synthetic dictionaries.

PS2: librw (commit 18532c2e, built locally with its NULL platform and a small harness) wrote PS2
dictionaries from generated pictures through its own PS2 driver: PAL8 and PAL4 with C8888 palettes
(swizzled; 4-bit also at library version 3.1.0.0, not swizzled), mipmap chains, sizes from 8 × 4
to 2048 × 1024 (including the large old-style rasters of version 0 and 1), C8888 and C1555 texels.
librw's `Raster::toImage` + `Image::convertTo32` decoded them; every texture decodes to the same
bytes here, and every file is rewritten byte for byte. Ten small ones (52 KB) are committed under
`Tests/.../Txd/Fixtures` with the SHA-256 of librw's output; the large ones were compared locally
(the `TXD_PS2_ORACLE_DIR` test).

GameCube: three real dictionaries from Shadow the Hedgehog (RenderWare 3.7.0.2, 7 textures: C4 and
C8 with RGB565 and RGB5A3 palettes, 1x1 to 1024x512; not committed) were decoded. Every struct is
exactly 108 + palette + texel bytes, and the texel length is exactly the block-padded level size.
The same texels and palettes wrapped in a TPL decode in wimgt 2.42a to the same RGBA bytes for four
textures and within 1 per colour channel (alpha exact) for the other three: wimgt rounds 5-bit
colours by 255/31 where the GX codec replicates bits (see `Formats/Bti/SPEC.md`). The SHA-256 of
each decode is in the `TXD_GC_SAMPLES` test; every file is rewritten byte for byte.

## Unverified

- Xbox native textures (swizzled 8888/565/PAL8, DXT1/3/5): checked only against synthetic data built
  from librw's layout, no real Xbox TXD was available.
- D3D9 DXT5 and the D3D9 raster formats 4444/1555/LUM8 are covered by synthetic tests only.
- No real PS2 TXD was available: the PS2 path is checked against librw's own writer and reader.
- PS2 C1555 palettes: librw's `rasterToImage` copies them unconverted (and its `convertPalette`
  tests C8888 twice, so it never reorders 16-bit CLUTs); here they are converted like C1555 texels
  and 256-entry ones reordered from CSM1, which is unverified.
- GameCube: no real dictionary with CMPR, direct formats (I4/I8/IA4/IA8/RGB565/RGB5A3/RGBA8) or
  mip chains was available; those follow the shared GX codec and rwlib's level loop. The headers
  before 3.3.0.3 (rwlib's `Generic32`/`Generic33`) are refused; no sample of them was found.
- Mip levels below the top one are not decoded on any platform.
