# PS3 GTF

Issue #768. Read and write.

## Sources

- **Rung 3/4:** PSL1GHT `rsx/gcm_sys.h` (MIT) — the `gcmTexture` record, format codes and the
  `GCM_TEXTURE_REMAP_*` bit layout.
- **Rung 2 in practice:** GtfDdsSharp (MIT licence file, but its README says it was ported from the
  proprietary PS3 SDK's `libgtfconv`). Read only to learn the file layout (header, attribute
  record, 128-byte alignment, big-endian texels, DXT never swizzled, the RSX bit interleave), and
  used as the oracle. No code taken.
- RPCS3 (GPL-2.0) was not needed.

## Layout (big-endian)

```
0x00 u32 version (GtfDdsSharp writes 0x02020000)   0x04 u32 bytes from the first texture to the end of the padded file   0x08 u32 texture count (1–255)
0x0C attribute records, 36 bytes each:
     u32 id, u32 offset of the texture (from file start), u32 texture byte size,
     gcmTexture: u8 format, u8 mip count, u8 dimension, u8 cubemap, u32 remap,
                 u16 width, u16 height, u16 depth, u8 location, u8 pad, u32 pitch, u32 offset
```

Texture data starts on 128-byte boundaries. The format byte is a code 0x81–0x9F with 0x20 = linear
(rows at `pitch` bytes) and 0x40 = unnormalized; without 0x20 the texels are swizzled.

Decoded formats (texels big-endian, inputs A, R, G, B):

| Code | Format | Notes |
| --- | --- | --- |
| 0x81 | B8 | the value feeds all four inputs; the remap picks (L8 = 1BBB, R8 = B000) |
| 0x82 | A1R5G5B5 | |
| 0x83 | A4R4G4B4 | |
| 0x84 | R5G6B5 | |
| 0x85 | A8R8G8B8 | bytes A, R, G, B |
| 0x86–0x88 | DXT1, DXT2/3, DXT4/5 | blocks in row order, never swizzled or byte-swapped |
| 0x97 | R5G5B5A1 | |
| 0x9D, 0x9E | D1R5G5B5, D8R8G8B8 | the D bits read as opaque alpha |

Remap: for each output A, R, G, B (bits 8–9, 10–11, 12–13, 14–15) a kind — 0 zero, 1 one,
2 remap — and the input it reads (bits 0–1, 2–3, 4–5, 6–7; A = 0, R = 1, G = 2, B = 3). A remap word
with all kinds zero is taken as the identity (0xAAE4) rather than a black, transparent texture.

Swizzled texels follow the RSX order: the bits of x and y interleave from the bottom, x first, while
both still have bits; the leftover high bits of the longer side follow (power-of-two sizes; other
sizes are padded). Only level 0, face 0, slice 0 is decoded.

## Writer

`FromRawImage` writes one linear A8R8G8B8 texture with the identity remap (lossless), version
0x02020000. `GtfWriter` serialises any model with 128-byte-aligned texture data.

## Detection

GTF has no signature. `MatchesSignature` accepts a header only if the texture count is 1–255 and
every attribute record has an RSX format code, a dimension of 1–3, a cubemap flag of 0/1, 1–13
levels, sizes within 4096×4096×512 and data inside the file after the records; it runs at detection
priority 900, after every format with a signature. The `.gtf` extension clashes with the Gene
Transfer Format text files, which fail the format-byte check.

## Refused (`NotSupportedException`)

Depth, HILO, float, X16/Y16X16, G8B8, R6G5B5 and the B8R8_G8R8 / R8B8_R8G8 packed formats;
swizzled volume textures.

## Verification

GtfDdsSharp (built locally) converted synthetic DDS files — A8R8G8B8, X8R8G8B8, R5G6B5,
A1R5G5B5, A4R4G4B4, L8, DXT1/3/5 at 16×8, 8×16 (swizzled and linear) and 12×10 (linear) — to GTF.
The committed tests decode each GTF and require pixel-exact agreement with this repository's DDS
reader on the source DDS. The fixtures are synthetic data written by an MIT-licensed tool.

## Unverified

No GTF file written by Sony's tools was available; the version word and header size word agree
with GtfDdsSharp's output but not with a Sony-made file; cube and volume layouts, and mip chains beyond level 0 are not confirmed.
