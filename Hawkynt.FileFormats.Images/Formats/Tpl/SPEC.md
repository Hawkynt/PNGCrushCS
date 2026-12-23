# Nintendo GameCube / Wii TPL texture palette library

Issue #748. Read and write; several pictures per file.

## Provenance

- Rung 1, converted: noclip.website (TypeScript, MIT) `src/rres/tpl.ts`. See
  `THIRD-PARTY-NOTICE.Tpl.txt`.
- Rung 4: the Custom Mario Kart Wiiki page "TPL"; libogc's use of the maximum LOD as the level count.
- Rung 2, oracle only: wimgt 2.42a (Wiimms SZS Tools, GPL-2.0), built and run locally.

Texels are decoded by the shared `GxTextureCodec` (see `Formats/Gvr/SPEC.md`).

## Layout (big-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 4 | magic `00 20 AF 30` |
| 0x04 | 4 | image count |
| 0x08 | 4 | image table offset (0x0C, or 0x1C after a TPLx header) |
| 0x0C | 16 | TPLx only: `TPLx`, real width, real height, icon count |
| table | 8 each | image header offset, palette header offset (0 when none) |

Image header (0x24 bytes): height (2), width (2), format (4), data offset (4), wrap S, wrap T,
min filter, mag filter (4 each), LOD bias (float), edge LOD, min LOD, max LOD, unpacked (1 each).
Palette header (0x0C bytes): entry count (2), unpacked (1), padding (1), palette format (4),
data offset (4).

## Behaviour

- Detected by the magic.
- The level count is `min(maxLOD + 1, full chain)`; a truncated chain keeps its whole levels.
- A TPLx picture is drawn at the real size of the extended header when its texels cover it.
- Refused before allocating: unknown formats, sides above 1024, image tables or palettes running past
  the file, data shorter than the first level.
- Written in wimgt's layout: header, table, then per picture palette header and colours (padded to
  four bytes), image header, texels aligned to 32 bytes. `FromRawImage` writes one RGBA8 picture.

## Verification

- wimgt wrote a 37×21 picture in every format, the palette formats C4, C8 and C14X2 with all three
  palette formats included. All decode as wimgt decodes them (RGB565/RGB5A3/CMPR within 1, see
  `Formats/Bti/SPEC.md`) and every file is written back byte for byte.
- The tests embed wimgt's 10×6 I8 and IA4 files.

## Unverified

- Mipmaps: wimgt writes TPL without them, so the maxLOD rule rests on libogc and the wiki.
- TPLx (Wii Fit / Mario Kart icons): no sample; implemented from the wiki.
