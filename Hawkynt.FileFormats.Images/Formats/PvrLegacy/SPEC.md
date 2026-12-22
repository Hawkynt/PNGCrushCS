# Legacy PowerVR texture (PVR v1/v2)

Issue #772. Imagination's texture container before PVR v3: a 44-byte header (version 1) or a
52-byte header ending in `PVR!` (version 2), followed by the texture data. Read and write; every
surface (cube face or volume slice) is an image.

## Provenance

- Rung 1: PowerVR Native SDK (MIT, Imagination Technologies), converted:
  - `FileDefinesPVR.h`: the legacy header, flags and pixel-type table;
  - `TextureReaderPVR.cpp`: how the data is laid out and how the surface count is derived;
  - `PVRTDecompress.cpp`: the PVRTC decoder, now `FileFormat.Core/BlockDecoders/PvrtcDecoder.cs`.

  See THIRD-PARTY-NOTICE.PvrLegacy.txt.
- Real files: cocos2d-x `tests/cpp-tests/Resources/Images` (MIT): version 2 files in every GL type,
  with v3 twins of the same pictures. The two PVRTC files are committed (base64) in
  `PvrLegacySampleTests`. The others are checked by hash when `PVR_LEGACY_SAMPLES` names the folder.
- Oracle: `PVRTDecompress.cpp` compiled locally. Its output for the two PVRTC samples, and for
  random words at ten sizes, is committed as SHA-256 values.

## Layout (little-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | u32 | header size: 44 (v1) or 52 (v2) |
| 4 | u32 | height |
| 8 | u32 | width |
| 12 | u32 | mipmap count, not counting the top level |
| 16 | u32 | flags (bits 8–31) and pixel type (bits 0–7) |
| 20 | u32 | data size (of one surface; ignored by the SDK and by this reader) |
| 24 | u32 | bits per pixel |
| 28 | u32 × 4 | red, green, blue, alpha masks (unreliable, see below) |
| 44 | u32 | `PVR!` (v2 only) |
| 48 | u32 | number of surfaces (v2 only) |

Flags:

| Bit | Meaning |
| --- | --- |
| 8 | mipmaps |
| 9 | twiddled (Morton order) |
| 10 | bump map |
| 12 | cube map: six faces per surface |
| 14 | volume |
| 15 | alpha |
| 16 | rows stored bottom first |

The data holds each surface in turn and, within it, every level, largest first. With the cube flag
there are max(1, surfaces / 6) × 6 surfaces, as the SDK reads them.

## Pixel types decoded

| Type | Layout |
| --- | --- |
| 0x00 MGL ARGB4444 | A in the top nibble |
| 0x01 MGL ARGB1555 | A in bit 15 |
| 0x02 / 0x13 RGB565 | R in the top bits |
| 0x03 MGL RGB555 | |
| 0x07 / 0x16 I8, 0x1B A8 | A8 decodes to black with alpha |
| 0x08 / 0x17 AI88 | byte 0 luminance, byte 1 alpha |
| 0x0C / 0x18 PVRTC 2bpp, 0x0D / 0x19 PVRTC 4bpp | via `PvrtcDecoder` |
| 0x10 RGBA4444 | R in the top nibble |
| 0x11 RGBA5551 | A in bit 0 |
| 0x12 RGBA8888, 0x1A BGRA8888 | bytes in that order |
| 0x14 RGB555 | as RGBA5551 without alpha |
| 0x15 RGB888 | bytes R, G, B |
| 0x20–0x24 DXT1–DXT5 | DXT2 and DXT4 are un-premultiplied |
| 0x36 ETC1 | |

Narrow fields are widened by bit replication. Twiddled uncompressed data is untwiddled: Morton order
with y in the lowest bit, and the remaining bits of the longer side on top. Compressed data ignores
the twiddle flag, as the SDK does.

The header masks are not used: the cocos2d-x RGB888 file has masks that contradict its byte order,
which matches its v3 twin exactly. The legacy RGBA4444 sample is a coarser encode than its twin.
The channel layout above is still the only one that lines up with it.

## Detection

- `.pvr` is shared with PowerVR v3 (`Formats/Pvr`, `PVR\x03`) and Dreamcast (`Formats/DreamcastPvr`,
  GBIX/PVRT).
- Version 2 is claimed by `PVR!` at offset 44.
- Version 1 has no magic. It is claimed only when every field is plausible:
  - header size 44;
  - sides 1–32768;
  - a decoded pixel type;
  - no flag above bit 16;
  - a bit count equal to the type's;
  - a mipmap count below the level count.

  The V.Flash PTX header, which also starts with 44, fails the height test.

## Writing

The writer emits version 2, GL RGBA8888, one surface, no mipmaps, with the alpha flag when the
picture is not opaque. Files read in other types are written back with their own header fields and
data unchanged.

## Refused (by name)

- PVRTC-II (0x1C, 0x1D).
- MGL RGB888 / ARGB8888 / ARGB8332 (0x04–0x06): no source or sample settles their byte order.
- MGL 1bpp (0x09) and the MGL YUV types (0x0A, 0x0B).
- Direct3D / DXGI / OpenVG types 0x25–0x35 and 0x40 and up (cocos2d-x's `bad_encoding` file is
  0x61).
- Twiddled uncompressed data with sides that are not powers of two.

## Unverified

- Twiddling and vertical flip of uncompressed data: no real file uses either.
- Cube maps, volumes and the DXT/ETC1 types: decoded per the SDK, no real file seen.
