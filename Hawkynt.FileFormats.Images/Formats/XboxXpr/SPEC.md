# Xbox packed resource (XPR0, XPR2)

Issue #783. Xbox packed resources (`.xpr`): `XPR0` of the original Xbox and `XPR2` of the Xbox 360,
read for their textures. Read and write. Each texture is exposed as an image.

## Provenance

- Rung 1: [xemu](https://github.com/xemu-project/xemu) `hw/xbox/nv2a/pgraph/swizzle.c`
  (LGPL-2.1-or-later), converted for the Z-order swizzle. See THIRD-PARTY-NOTICE.XboxXpr.txt.
- [xboxdevwiki/XPR](https://xboxdevwiki.net/XPR) for the container and the format word.
- Rung 1: [xenia](https://github.com/xenia-project/xenia) (BSD-3-Clause), converted for XPR2:
  `src/xenia/gpu/texture_address.h` (`TiledCombine`, `Tiled2D`), `src/xenia/gpu/xenos.h` (fetch
  constant, format, endian and swizzle codes), `shaders/texture_load_ctx1.cs.xesl` and
  `shaders/pixel_formats.xesli` (CTX1). See THIRD-PARTY-NOTICE.XboxXpr.txt.
- Rung 1: [simontime/XPR2](https://github.com/simontime/XPR2) (Unlicense) for the XPR2 header,
  the 16-byte resource entries and the string table.
- The format notes of two MIT-licensed tools that read real XPR2 files: the Peace Walker
  localisation tool (`src/pwfont.py`: header size counted from offset 12, 24-byte entries, the
  52-byte D3D texture header with the fetch constant at +28, data at 12 + header size) and
  eternal-sonata-studio (data on a 4 KiB boundary after the header). Read as documentation.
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

## XPR2 (big-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `XPR2` |
| 4 | u32 | header size, counted from offset 12 |
| 8 | u32 | data size |
| 12 | u32 | resource count |
| 16 | | resource entries |

An entry is `type` (FourCC: `TX2D`, `USER`, `VBUF`, …), `offset`, `size`, `name offset`; all offsets
count from 12. simontime's tool reads 16-byte entries; later files have 24 (two zero words, at
+12 and +20, the name offset at +16). The reader takes the stride whose entries all have printable
types and name offsets after the table. A `TX2D` offset points at a 52-byte D3D texture header in
the header area: seven words (Common, reference count, fences, identifier, flushes), then the six
words of the `GPUTEXTURE_FETCH_CONSTANT`:

- word 0: pitch in texels / 32 (bits 22–30), tiled (bit 31);
- word 1: format (bits 0–5), endian (6–7: none, 8in16, 8in32, 16in32), stacked (10), base address in
  4 KiB pages (12–31) from the start of the data (offset 12 + header size);
- word 2: width − 1 (bits 0–12), height − 1 (13–25);
- word 3: destination selection (bits 1–12, three bits each for x, y, z, w: component 0–3, 4 zero,
  5 one);
- word 5: dimension (bits 9–10: 1D, 2D, 3D, cube).

Decoding swaps the stored words first, then untiles or removes the pitch, then decodes texels into
components x, y, z, w (counted from the least significant bits of an element; a format with fewer
components repeats its last one into the rest), then applies the destination selection.

| Code | Format | Bytes / block |
| --- | --- | --- |
| 2, 8, 9 | 8, 8_A, 8_B | 1 |
| 3 / 4 / 15 | 1_5_5_5 / 5_6_5 / 4_4_4_4 | 2 |
| 10 | 8_8 | 2 |
| 6 | 8_8_8_8 | 4 |
| 18 / 19 / 20 | DXT1 / DXT2_3 / DXT4_5 (BC1 / BC2 / BC3) | 8 / 16 / 16 per 4 × 4 |
| 49 | DXN (BC5) | 16 per 4 × 4 |
| 59 | DXT5A (BC4) | 8 per 4 × 4 |
| 60 | CTX1: two 8:8 end points, 2-bit codes (0, 1, 2:1, 1:2 mixes) | 8 per 4 × 4 |

Tiled levels have pitch and height rounded up to 32 blocks and use xenia's `Tiled2D`: 32 × 32-block
macro tiles in row order, micro tiles, and pipe/bank bits. With fewer than four bytes a block,
consecutive macro tiles share their 4 KiB pages, so an odd number of macro tiles spans more than
pitch × height × bytes; the level size is the end of its furthest block. A file may end before the padding of the
last macro tiles; the reader then requires only the furthest visible block. Linear levels have
rows of the pitch, rounded up to 256 bytes. Only the top level is decoded; a stacked texture shows
its first slice.

The writer stores each XPR2 texture's fetch constant and data as given (16-byte entries, D3D
header with Common 3 and reference count 1, header padded so the data starts on a 4 KiB boundary,
each texture on its own page, its page number written into the base address).
`FromRawImageXbox360` makes one 8_8_8_8 tiled texture stored A, R, G, B (endian 8in32, selection
Z, Y, X, W), as D3D lays out its A8R8G8B8. `FromRawImage` still makes an XPR0.

## Refused

- Cube maps and volume textures of XPR0, and XPR2 textures of dimension 1D, 3D or cube (`TXCM`,
  `TX3D` resources are skipped; a file with nothing else is refused by name). There is no sample to
  verify the face and slice layout (xenia's `Tiled3D` would apply).
- XPR2 formats not in the table, for example 32-bit and float formats, 2_10_10_10, YUV and depth.
- Colour formats not in the table, for example V8U8, L6V5U5, YUV and depth.
- Resource types 5–7.
- A header without its end marker, and textures or palettes whose data lies outside the file.
  This is checked before allocating.

## Verification

- The swizzle matches xemu's `unswizzle_box`, compiled locally from the source, on generated data
  (SHA-256 values in the tests).
- The Xenos untiling matches ReverseBox's `unswizzle_x360` (GPL-3.0, run locally as an oracle only;
  it follows the XGAddress2DTiled formulas, not xenia's code) on generated data for 1, 2, 4, 8 and
  16 bytes a block, aligned and unaligned sizes (SHA-256 values in the tests).
- The containers were laid out by hand from the descriptions. No real XPR0 or XPR2 file was
  available.

## Unverified

- Real XPR0 and XPR2 files: the XPR2 entry stride detection, the base address origin, the
  component order of 16-bit formats and of CTX1 (xenia itself calls the CTX1 channel order
  uncertain), and the D3D header words the writer fills in.
- Mip-map levels below the top one, which are not decoded (XPR0 or XPR2), and packed mip tails.
