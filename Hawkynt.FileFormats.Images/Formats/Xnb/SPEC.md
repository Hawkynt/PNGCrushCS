# XNA / MonoGame content (XNB) textures

Issue #750. Read and write (the writer produces uncompressed files).

## Sources

- **Rung 3:** Microsoft, "XNB Format" for XNA Game Studio 4.0 (published specification) — header,
  compression flags, type-reader table, 7-bit encoded integers, the Texture2D/Texture3D/TextureCube
  records and SurfaceFormat 0–19.
- **Rung 1:** xnbcli (LGPL-3.0, LeonBlade) — the XMemCompress frame loop (`app/Presser/Lzx.js`) and
  the compressed-size field (`app/Xnb/index.js`); see THIRD-PARTY-NOTICE.Xnb.txt.
- **Rung 1 (linked):** CompressionWorkbench `Compression.Core/Dictionary/Lzx` (LGPL-3.0-or-later,
  same owner), linked into the build like the other CompressionWorkbench files.
- **Rung 2, values only:** MonoGame (MS-PL) — the MonoGame-only SurfaceFormat numbers (20–101) and
  the LZ4 flag 0x40, taken as interoperability values; no code converted.
- `FileFormat.Core.Lz4Block` (repository code) for LZ4 blocks.

## Layout (little-endian)

```
0x00 "XNB"  u8 platform ('w' Windows, 'x' Xbox 360, 'm' Phone, 'a'/'i'/'d'/… MonoGame)  u8 version (5)
0x05 u8 flags: 0x01 HiDef, 0x40 LZ4 (MonoGame), 0x80 LZX
0x06 u32 file size
0x0A [compressed: u32 decompressed size, then the compressed rest]
content: 7-bit count of type readers, each (7-bit-length UTF-8 name, i32 version);
         7-bit shared-resource count; 7-bit type id of the primary asset (1-based)
Texture2D:   i32 SurfaceFormat, u32 width, u32 height, u32 mips, mips × (u32 size, bytes)
Texture3D:   i32 SurfaceFormat, u32 width, u32 height, u32 depth, u32 mips, mips × (u32 size, bytes)
TextureCube: i32 SurfaceFormat, u32 size, u32 mips, 6 faces × mips × (u32 size, bytes)
```

LZX (XMemCompress): frames of `0xFF, BE16 output size, BE16 packed size` or `BE16 packed size`
(32 768 output bytes); the packed bytes form one LZX stream with a 64 KiB window, the cabinet
arrangement of LZX. LZ4: one raw LZ4 block.

SurfaceFormat decoding: Color (R, G, B, A), Bgr565, Bgra5551 (alpha bit 15), Bgra4444 (alpha top
nibble), Dxt1/3/5 (+sRGB, Dxt1a), Rgba1010102, Rg32, Rgba64, Alpha8 (black with alpha), Single,
Vector2, Vector4, HalfSingle, HalfVector2, HalfVector4, HdrBlendable (as HalfVector4), MonoGame Bgr32,
Bgra32, sRGB variants, PVRTC, ETC1, ETC2, ASTC. Texels are returned as stored: XNA's
premultiplied-alpha content pipeline output is not un-premultiplied (xnbcli does).

Images: Texture2D one, TextureCube six faces (+X, −X, +Y, −Y, +Z, −Z), Texture3D one per slice; each
decoded at the largest level.

## Writer

`XnbWriter` writes version 5, uncompressed (the HiDef flag kept), with the model's type readers and
levels. `FromRawImage` writes a Windows Texture2D in Color format with the XNA 4.0 Texture2DReader
name (lossless).

## Detection

`XNB`, a letter, version 4 or 5.

## Refused

- `NotSupportedException`: version 4 (XNA 3.x); assets whose primary reader is not a texture
  reader (named in the message); NormalizedByte2/4; ATC formats; LZX when built without the
  CompressionWorkbench sibling.
- `InvalidDataException`: file size beyond the data; a decompressed size the packed data cannot
  produce (LZ4 255:1, LZX 2048:1); more than 256 type readers or 4096-byte names; dimensions outside
  1–65536; more than 32 mips; levels beyond the content or shorter than their format needs.

## Verification

- The 19 Texture2D/TextureCube files of MonoGame's test assets (`Tests/Assets/Textures`, MonoGame
  commit b7fbee8f9373d472c91f1c7bacea63af8d2574cf; Color, Bgra4444, DXT1, DXT5, cube DXT1) all read.
  17 of them were exported with xnbcli 1.0.7 (commit 499929e44593c65c66962a3aec3199e1f42b586c; it
  fails on the Bgra4444 and cube files) and compared: identical alpha everywhere, identical RGB on
  opaque texels; RGB differs only under alpha 0 in the two DXT-with-alpha files (xnbcli's DXT decoder
  zeroes it) and by 1 in one DXT1 file (interpolation rounding).
- LZ4: xnbcli packed a synthetic 24×10 picture with its LZ4 option (platform `a`); the reader
  restores it exactly. That file is committed as the test `Lz4File_WrittenByXnbcli_DecodesToItsSource`.

## Unverified

- XMemCompress (LZX, flag 0x80) has no real-file check: no LZX-compressed texture was available and
  xnbcli cannot write LZX. The path is covered by the CompressionWorkbench LZX tests and by the frame
  loop conversion only.
- Premultiplied alpha (the XNA content pipeline default) is returned as stored, and the writer
  stores straight alpha. xnbcli divides Color texels by their alpha on export, so it shows the
  writer's semi-transparent texels brighter; opaque texels come out unchanged.
- MonoGame-only surface formats other than ATC are decoded through the shared block decoders;
  none was checked against a real MonoGame-built file.
