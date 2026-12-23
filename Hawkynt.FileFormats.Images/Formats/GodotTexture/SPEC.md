# Godot compressed texture (`.ctex`, `.stex`)

Issue #757. Read and write.

## Sources

- **Rung 1:** Godot Engine (MIT) — 4.x `scene/resources/compressed_texture.cpp/.h`
  (`CompressedTexture2D::_load_data`, `get_image`), `core/io/image.h/.cpp` (`Image::Format`,
  `_get_dst_image_size`, `convert`), `modules/basis_universal/image_compress_basisu.cpp`
  (transcode hint), `drivers/png/image_loader_png.cpp` and `modules/webp/webp_common.cpp` (payload
  tags); 3.x `scene/resources/texture.cpp/.h` (`StreamTexture::_load_data`) and `core/image.h`.
  Constants and layouts converted; see THIRD-PARTY-NOTICE.GodotTexture.txt.
- **Oracle:** GDRE Tools (gdsdecomp, MIT) test assets — Godot 4 `.ctex` files with their source
  pictures.

## Layout (little-endian)

Godot 4, `GST2`:

```
0x00 "GST2"  u32 version (1)  u32 width  u32 height  u32 format flags  i32 mipmap limit  u32 reserved × 3
0x24 u32 data format (0 image, 1 PNG, 2 WebP, 3 Basis Universal)  u16 width  u16 height  u32 mipmaps  u32 Image::Format
0x34 payload
```

The outer size is what the texture reports (a size override when it differs); the inner size sizes
the data. PNG/WebP: `mipmaps + 1` times `u32 size, bytes` (PNG payloads start with `"PNG "`).
Basis Universal: `u32 size`, then `u32 hint` (0 RG, 1 RGB, 2 RGBA, 3 RG stored as RA, 4 R, 5 HDR RGB;
bit 31 set when a KTX2 file follows instead of a `.basis` file) and the file. Image: raw texels of
every level, largest first, to the end of the file.

Godot 3, `GDST`:

```
0x00 "GDST"  u16 width  u16 custom width  u16 height  u16 custom height  u32 texture flags
0x10 u32 format word: Image::Format in bits 0–19, PNG 1<<20, WebP 1<<21, stream 1<<22, has mipmaps 1<<23
0x14 PNG/WebP: u32 count, then count × (u32 size, bytes; WebP may carry a "WEBP" tag); otherwise raw texels
```

`Image::Format` (Godot 4 numbering; Godot 3 has RGBA5551 at 7, PVRTC 2/2A/4/4A at 25–28 and ETC
from 29, which the reader maps): L8, LA8, R8, RG8, RGB8, RGBA8, RGBA4444, RGB565, RF, RGF, RGBF,
RGBAF, RH, RGH, RGBH, RGBAH, RGBE9995, DXT1/3/5, RGTC R/RG, BPTC RGBA/RGBF/RGBFU, ETC, ETC2 R11,
R11S, RG11, RG11S, RGB8, RGBA8, RGB8A1, ETC2 RA-as-RG, DXT5 RA-as-RG, ASTC 4×4 (+HDR), 8×8 (+HDR),
R16, RG16, RGB16, RGBA16, R16I–RGBA16I, ASTC 6×6 (+HDR).

Decoding returns the largest level: L8 grey, LA8 grey+alpha, R8/RG8 with the missing channels
zero, RGBA4444 (red in the top nibble), RGB565 (red in the top bits), RGBA5551 (alpha in bit 0),
floats and halves as float pictures, RGBE9995 as `m × 2^(e − 24)`, 16-bit channels as 16-bit
pictures, block formats through the shared block decoders (RA-as-RG formats move alpha into
green). PNG/WebP payloads are converted to the header format as `Image::convert` does (Rec. 709
integer luminance for L8/LA8, dropped channels for R8/RG8/RGB8). Basis payloads are transcoded by
this repository's Basis/KTX2 readers and their channels arranged by the hint.

## Writer

`GodotTextureWriter` writes GST2 or GDST from the model (Godot 3 format numbers and PNG/WebP bits
rebuilt). `FromRawImage` writes a Godot 4 texture with one lossless RGBA8 PNG payload, no mipmaps.

## Detection

Magic `GST2` or `GDST` at offset 0.

## Refused

- `NotSupportedException`: `GSTL`, `GD3T`, `GDAT` (layered and 3D textures); signed EAC
  (ETC2 R11S/RG11S), ASTC HDR and the unnormalised integer formats R16I–RGBA16I.
- `InvalidDataException`: unknown versions, data formats or image formats; zero or oversized
  dimensions (outer size beyond 2^24 or 2^28 pixels, embedded pictures beyond 16384); payload sizes
  beyond the file; raw texels shorter than the largest level; an embedded PNG whose IHDR size is
  not the header's.

## Verification

GDRE Tools test assets (gdsdecomp commit e2780fcc73ab14083967d3945e513d1f6af1dbd0, Godot 4.4/4.7
`.ctex`): the five lossless bmfont textures (8-bit PNG and TGA sources, PNG payload and raw L8/RGBA8
images) decode identical to their source pictures; `enemyFlyingAlt_1.png` and
`test-32bpp-unpacked-png-binary_0.png` have identical alpha and identical RGB wherever alpha ≥ 20 —
below that Godot's importer rewrote the colour (`fix_alpha_border`), so the file differs from the
source picture there, not from Godot's own decode. The test asset files are not committed; the tests
use synthetic textures.

## Unverified

- Godot 3 `.stex`: synthetic tests only.
- Basis Universal payloads and the VRAM formats (S3TC, BPTC, ETC2, ASTC) are covered by synthetic
  blocks through the shared decoders, not by real Godot exports.
- Lossy WebP payloads are decoded by the repository's WebP reader; no lossy-WebP `.ctex` was compared.
