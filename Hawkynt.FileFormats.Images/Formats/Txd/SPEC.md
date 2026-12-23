# RenderWare Texture Dictionary (TXD)

Issue #749. Read and write. PC (D3D8, D3D9) and Xbox native textures are decoded; PS2 and
GameCube native textures are kept but refused by name.

## Sources

- **Rung 1:** librw (MIT, aap) — `src/texture.cpp` (`TexDictionary::streamRead`),
  `src/d3d/d3d8.cpp`, `src/d3d/d3d9.cpp`, `src/d3d/xbox.cpp` (`readNativeTexture`, `unswizzle`,
  level sizes), `src/d3d/d3d.cpp` (`rasterToImage`), `src/d3d/rwxbox.h` (Xbox D3DFMT codes),
  `src/rwbase.h` (platform ids, chunk ids). Converted; see THIRD-PARTY-NOTICE.Txd.txt.
- **Rung 1 (oracle):** FFmpeg's `libavcodec/txd.c` (LGPL-2.1) decodes D3D8/D3D9 8888, PAL8 and
  DXT1/3; used as oracle only, nothing converted.
- The Xbox Z-order unswizzle reuses `Formats/XboxXpr/XboxSwizzle` (already in the repository).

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

Each texture is one image (`ImageCount` = texture count); `ToRawImage(file, i)` decodes texture
*i*'s largest level to RGBA32.

## Writer

`TxdWriter` serialises the model: D3D8/D3D9/Xbox structs are rebuilt from the fields, other
platforms keep the struct body they were read with. `FromRawImage` builds a dictionary of one D3D9
A8R8G8B8 texture (lossless), library stamp 0x1803FFFF (3.6.0.3, as GTA San Andreas writes).

## Detection

No magic bytes of its own: `MatchesSignature` requires chunk type 0x16, a first child of type 1
with size 4 and the same library stamp as the dictionary. A RenderWare model (`.dff`, clump 0x10)
is not taken.

## Refused

- `NotSupportedException`: PS2 native textures (GS memory layout, CLUT swizzle), GameCube and any
  other platform, D3D9 compressed formats other than DXT1–5, raster formats outside the list above.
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

## Unverified

- Xbox native textures (swizzled 8888/565/PAL8, DXT1/3/5): checked only against synthetic data built
  from librw's layout, no real Xbox TXD was available.
- D3D9 DXT5 and the D3D9 raster formats 4444/1555/LUM8 are covered by synthetic tests only.
- PS2 and GameCube native textures are refused (`NotSupportedException`), not decoded.
