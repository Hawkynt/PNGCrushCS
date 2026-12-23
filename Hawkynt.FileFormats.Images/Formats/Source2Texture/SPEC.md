# Source 2 compiled texture (`.vtex_c`)

Issue #777. Read-only: compiled resources are produced by Valve's resource compiler from source
art, carry engine-side metadata (REDI/RED2 blocks, compile parameters) that has no counterpart in a
plain picture, and are not authored by hand; a writer would produce files no tool consumes.

## Sources

- **Rung 1:** ValveResourceFormat (MIT) — `Resource/Resource.cs` (resource header, block table),
  `Resource/ResourceTypes/Texture.cs` (VTEX header, extra data, compressed mip sizes, level sizes,
  display size, embedded images), `Resource/Enums/VTexFormat.cs`, `VTexExtraData.cs`,
  `VTexFlags.cs`. Converted; see THIRD-PARTY-NOTICE.Source2Texture.txt.
- **Oracle:** ValveResourceFormat's test textures (`Tests/Files/Textures`, 46 files), decoded locally;
  not committed.
- Repository code: `Lz4Block`, `ZstdCodec`, PNG/JPEG/WebP readers, shared block decoders.

## Layout (little-endian)

```
0x00 u32 file size  u16 header version (12)  u16 resource version  u32 block-table offset (from 0x08)  u32 block count
block table: count × (char type[4], u32 offset (from this field), u32 size)
```

The `DATA` block holds the texture header. Resource version ≥ 1 (VTEX version 1):

```
+0x00 u16 version (1)  u16 flags (0x10 cube, 0x20 volume, 0x40 array, …)  f32 reflectivity[4]
+0x14 u16 width  u16 height  u16 depth  u8 format  u8 mip count  u32 picmip
+0x20 u32 extra-data offset (from this field)  u32 extra-data count
extra data: count × (u32 type, u32 offset (from this field), u32 size)
  type 3 metadata: u16, u16 display width, u16 display height
  type 4 compressed mip sizes: u32 method (0 none, 1 LZ4 block, 2 Zstandard), u32 offset (from this field), u32 count, count × i32
```

Resource version 0 (with an `NTRO` block): `u16 width, height, depth, i8 format (0 RGBA8888, 5 I8,
13 DXT1, 15 DXT5), u8 mips, u32 picmip, u16 multisample, u16 flags (shifted four bits up)`.

Texels follow the DATA block, smallest mip first; each level is `CalculateBufferSizeForMipLevel`
bytes (block formats padded to whole 4×4 blocks; cubes six faces; volumes halve depth), or its
compressed size when one is listed and smaller. PNG/JPEG/WebP formats embed one picture (PNG to
its IEND chunk, WebP for its RIFF size, JPEG to the end).

Decoded: DXT1 (alpha dropped, as ValveResourceFormat does), DXT5, ATI1N (BC4, grey), ATI2N (BC5), BC6H,
BC7, ETC2, ETC2_EAC, R11_EAC (grey), RG11_EAC, I8, IA88, RGBA8888, BGRA8888, R8, R16, RG1616,
RGBA16161616, R16F, RG1616F, RGBA16161616F, R32F, RG3232F, RGB323232F, RGBA32323232F, R32_UINT
(clamped), and the embedded formats. Images: one per depth slice, six per cube layer; level 0,
cropped to the display size.

## Detection

No magic: `MatchesSignature` (detection priority 900) requires header version 12, 1–64 blocks with
upper-case or digit type names inside the file, a `DATA` block and a VTEX header that passes the
format checks.

## Refused

- `NotSupportedException`: A8 (ValveResourceFormat does not decode it either); legacy formats other
  than the four above.
- `InvalidDataException`: everything outside the file, unknown versions/formats/compression
  methods, mip counts outside 1–16, mip chains longer than the data, compressed levels that cannot
  expand to their size.
- Not applied: the REDI/RED2-driven post-processing ValveResourceFormat performs when exporting
  (YCoCg to RGB, HemiOct and DXT5nm normal reconstruction, normalisation); such textures are
  returned with their stored channels.

## Verification

ValveResourceFormat's 46 test textures (commit e0af66cba15ca08a774b13d6f4e0512e60c44e85) all read
and decode. Compared with the PNGs stored beside them: BGRA8888, DXT1 cube, DXT5, JPEG_DXT5 and ATI1N
are identical, ATI2N within 1, BC7 identical except in its 70 mode-1 blocks, where this decoder
agrees with a decode written from the BPTC tables and the stored PNG is off by up to 40. Other
known differences: `RGBA8888_red_large`'s stored PNG has red and blue
swapped against ValveResourceFormat's current decoder (and its name), which this reader follows;
the PNG-embedded sample differs only in the colour of fully transparent texels, which are taken from
the embedded PNG as is; `279115896_png` differs in alpha because the repository PNG reader ignores
the `tRNS` colour key of RGB PNGs. These files belong to ValveResourceFormat's test suite and are not
committed; the tests use synthetic resources.

## Unverified

- BC6H, ETC2 and R11/RG11 EAC textures decode but have no reference PNG to compare with.
- Zstandard-compressed mips (method 2) and resource version 0 with an `NTRO` block: synthetic tests
  only.
- The REDI/RED2 post-processing listed under Refused is not applied.
