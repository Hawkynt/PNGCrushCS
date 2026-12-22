# Nintendo Wii TEX0 texture (BRRES subfile, `.tex0` / `.brtex`)

Issue #767. Read and write.

## Provenance

- Rung 1, converted: noclip.website (TypeScript, MIT) `src/rres/brres.ts`. See
  `THIRD-PARTY-NOTICE.Tex0.txt`.
- Rung 4: the Custom Mario Kart Wiiki pages "TEX0", "PLT0" and "BRRES (File Format)".
- Rung 2, oracle only: wimgt 2.42a (Wiimms SZS Tools, GPL-2.0), built and run locally.

Texels are decoded by the shared `GxTextureCodec` (see `Formats/Gvr/SPEC.md`).

## Layout (big-endian, 0x40-byte header)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 4 | `TEX0` |
| 0x04 | 4 | subfile length (the name record after the texels not included) |
| 0x08 | 4 | version: 1 or 3 |
| 0x0C | 4 | offset of the enclosing BRRES (negative inside one, 0 when exported) |
| 0x10 | 4 | texel offset (0x40) |
| 0x14 | 4 | name offset, from the subfile start |
| 0x18 | 4 | flags, bit 0 colour-indexed |
| 0x1C | 2 | width |
| 0x1E | 2 | height |
| 0x20 | 4 | GX format |
| 0x24 | 4 | image count |
| 0x28 | 4 | minimum LOD (float) |
| 0x2C | 4 | maximum LOD (float) |
| 0x30 | 4 | path offset (kept) |

The name is stored as a 32-bit length, the characters and a NUL, padded to four bytes; the name
offset points at the characters.

PLT0 (palette subfile, `.plt0` beside the file): `PLT0`, length, version 1 or 3, BRRES offset,
data offset (0x10 into the section), name offset, palette format (4), entry count (2), then the colours.

## Behaviour

- Detected by `TEX0` followed by version 1 or 3. Version 2 has a second section and is refused by name.
- Levels: `min(image count, ceil(maxLOD) + 1)`, clamped to the full chain.
- Bit 0 of the flags has to agree with the format being indexed; otherwise the file is refused.
- An indexed texture read by path takes its palette from the `.plt0` of the same name; without one it
  is drawn with a grey ramp. Writing an indexed texture by path writes that `.plt0`.
- Refused before allocating: sides outside 1–1024, unknown formats, levels past the end of the file.
- `FromRawImage` writes a version-3 RGBA8 texture named `texture`.

## Verification

- wimgt wrote a 37×21 picture in every direct format, with three mipmaps for CMPR and RGBA32: every
  level decodes as wimgt decodes it (RGB565/RGB5A3/CMPR within 1, see `Formats/Bti/SPEC.md`) and
  every file is written back byte for byte. The tests embed wimgt's 10×6 IA8 file with two mipmaps.

## Unverified

- Indexed TEX0 with PLT0: wimgt converts palettes to direct formats when it writes TEX0, so the
  palette path is checked only against hand-built files.
- Textures inside a BRRES archive are not extracted; only standalone subfiles are read.
