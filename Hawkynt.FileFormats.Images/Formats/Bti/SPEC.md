# Nintendo GameCube BTI texture

Issue #765. Read and write.

## Provenance

- Rung 1, converted: gclib (Python, MIT) `gclib/bti.py` for the header layout. See
  `THIRD-PARTY-NOTICE.Bti.txt`.
- Rung 4: the Custom Mario Kart Wiiki pages "BTI" and "Image Formats".
- Rung 2, oracle only: wimgt 2.42a (Wiimms SZS Tools, GPL-2.0), built and run locally; Dolphin was
  not consulted.

The texels go through the shared `FileFormat.Core/BlockDecoders/GxTextureCodec.cs` (see
`Formats/Gvr/SPEC.md`), which this issue extended with mipmap-level sizes and palette building.

## Layout (big-endian, 32-byte header)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 1 | GX texture format |
| 0x01 | 1 | alpha setting |
| 0x02 | 2 | width (1–1024) |
| 0x04 | 2 | height (1–1024) |
| 0x06 | 1 | wrap S (0–2) |
| 0x07 | 1 | wrap T (0–2) |
| 0x08 | 1 | palettes enabled |
| 0x09 | 1 | palette format (IA8, RGB565, RGB5A3) |
| 0x0A | 2 | palette entry count |
| 0x0C | 4 | palette offset, from the header start |
| 0x10 | 3 | kept as read |
| 0x13 | 1 | maximum anisotropy |
| 0x14 | 1 | minification filter |
| 0x15 | 1 | magnification filter |
| 0x16 | 1 | minimum LOD (signed) |
| 0x17 | 1 | maximum LOD (signed) |
| 0x18 | 1 | image count, the full-size level included (0 read as 1) |
| 0x19 | 1 | kept as read |
| 0x1A | 2 | LOD bias (signed) |
| 0x1C | 4 | image offset, from the header start |

Levels follow one another from the image offset, each `max(1, side >> level)` padded to whole blocks.

## Behaviour

- The format has no magic, so it is detected by the `.bti` extension only.
- Refused before allocating: unknown texture or palette formats, wrap modes above 2, sides outside
  1–1024, more levels than the full chain, a chain or palette running past the file.
- An indexed texture without a palette is drawn with a grey ramp.
- Everything is kept as read, so a file read and written again is byte-identical (checked on all 18
  gclib files and all wimgt files below). `FromRawImage` writes lossless RGBA8 with linear filters.

## Verification

- wimgt wrote a synthetic 37×21 picture in every format (I4, I8, IA4, IA8, RGB565, RGB5A3, RGBA32,
  CMPR, with and without three mipmaps); every level decodes as wimgt decodes it, except that
  RGB565/RGB5A3/CMPR colours differ by at most 1 where wimgt scales five- and six-bit channels
  instead of replicating bits (gclib replicates, as this package and the hardware do).
- gclib wrote C4, C8 and C14X2 with IA8, RGB565 and RGB5A3 palettes and one and three levels; every
  level decodes exactly as gclib renders it.
- The tests embed a wimgt RGBA32 file and a gclib C8/RGB5A3 file with two levels.

## Unverified

- No game file was used. wimgt converts palette textures to direct formats when writing BTI, so the
  indexed paths rest on gclib alone.
