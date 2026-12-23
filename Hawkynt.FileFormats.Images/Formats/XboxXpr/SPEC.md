# Xbox packed resource (XPR0)

Issue #783. Original-Xbox packed resources (`.xpr`, signature `XPR0`), read for their textures.
Read and write. Each texture is exposed as an image. XPR2 (Xbox 360) is refused (see below).

## Provenance

- Rung 1: [xemu](https://github.com/xemu-project/xemu) `hw/xbox/nv2a/pgraph/swizzle.c`
  (LGPL-2.1-or-later), converted for the Z-order swizzle. See THIRD-PARTY-NOTICE.XboxXpr.txt.
- [xboxdevwiki/XPR](https://xboxdevwiki.net/XPR) for the container and the format word.
- The format notes of a public Ninja Gaiden Black porting project, which walked real files, for:
  - header-relative data offsets;
  - unaligned header sizes;
  - the 24-byte push buffer and user-data headers;
  - P8 palettes;
  - DXT stored unswizzled.

## Layout (little-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `XPR0` |
| 4 | u32 | total size |
| 8 | u32 | header size (data starts here; usually padded with 0xAD to 2048, not always) |
| 12 | | resource headers, until a u32 of `0xFFFFFFFF` |

Every resource header starts with a `Common` word (type in bits 16–18) and a data offset relative to
the header size.

| Type | Resource | Header bytes |
| --- | --- | --- |
| 0 | vertex buffer | 12 |
| 1 | index buffer | 12 |
| 2 | push buffer | 24 |
| 3 | palette (size in bits 30–31: 256/128/64/32 entries of D3DCOLOR) | 12 |
| 4 | texture: Common, Data, Lock, Format, Size | 20 |
| `0x80000000` | user data: u32 size, then that many bytes | 8 + size |

The texture `Format` word is the NV2A `SET_TEXTURE_FORMAT` register:

- bit 2: cube map;
- bits 4–7: dimensions;
- bits 8–15: colour format;
- bits 16–19: mip-maps;
- bits 20–23: log2 width;
- bits 24–27: log2 height.

For linear textures, `Size` holds width − 1 (bits 0–11), height − 1 (12–23) and pitch / 64 − 1
(24–31).

| Code | Format | Layout |
| --- | --- | --- |
| 0x02 / 0x03 | A1R5G5B5 / X1R5G5B5 | swizzled |
| 0x04 | A4R4G4B4 | swizzled |
| 0x05 | R5G6B5 | swizzled |
| 0x06 / 0x07 | A8R8G8B8 / X8R8G8B8 | swizzled |
| 0x0B | P8 with a D3DCOLOR palette | swizzled |
| 0x0C / 0x0E / 0x0F | DXT1 / DXT3 / DXT5 | linear 4 × 4 blocks |
| 0x11 / 0x12 / 0x1E / 0x3F | R5G6B5 / A8R8G8B8 / X8R8G8B8 / A8B8G8R8 | linear with pitch |
| 0x19 | A8 (shown as white with alpha) | swizzled |
| 0x3A | A8B8G8R8 | swizzled |

The swizzle interleaves the bits of x and y, x in the lowest bit. Bits of the longer side continue
after the shorter side runs out.

A P8 texture takes the palette resource that follows it, or else the only palette in the file. Only
the top mip-map is decoded.

The writer stores one A8R8G8B8 texture: swizzled when both sides are powers of two, otherwise linear
(0x12) with a pitch rounded up to 64 bytes. It writes 0xAD padding to 2048 bytes and aligns data to
128 bytes.

## Refused

- **XPR2 (Xbox 360)**, by name. It needs the Xenos fetch constant, an endian swap and Xenos 2D
  tiling. The tiling exists in xenia (BSD) but could not be verified without a real XPR2 file.
- Cube maps and volume textures (no sample to verify the face layout).
- Colour formats not in the table, for example V8U8, L6V5U5, YUV and depth.
- Resource types 5–7.
- A header without its end marker, and textures or palettes whose data lies outside the file.
  This is checked before allocating.

## Verification

- The swizzle matches xemu's `unswizzle_box`, compiled locally from the source, on generated data
  (SHA-256 values in the tests).
- The container was laid out by hand from the description. No real XPR0 file was available.

## Unverified

- Real XPR0 files.
- Mip-map levels below the top one, which are not decoded.
