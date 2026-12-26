# Sony ARQ (pixel-shift multi-shot composite)

Issue #617. Sony's Imaging Edge merges a Pixel Shift Multi Shooting burst (4 or 16 exposures) into an
`.arq` file: an ARW-shaped TIFF whose raw directory holds four samples per pixel, so every pixel has
red, green, green and blue without interpolation. Read-only, as the issue scopes it.

## Sources

- Rung 1: LibRaw 0.22 (LGPL-2.1 / CDDL-1.0): `src/metadata/tiff.cpp` (`apply_tiff`: Make Sony, four
  samples per pixel, strip bytes = width × height × 8) and `src/decoders/decoders_libraw.cpp`
  (`sony_arq_load_raw`: four 16-bit words per pixel; LibRaw swaps the last two and calls the order
  RGBG). Converted; see THIRD-PARTY-NOTICE.SonyArq.txt.
- Rung 3: ExifTool's Sony tag tables for tags 0x7310 (BlackLevel) and 0x7313 (WB_RGGBLevels).

## Layout

A TIFF (`II*\0`) with Make `SONY` in IFD0. The raw directory (a SubIFD in the sample) has:

| Tag | Value |
| --- | --- |
| ImageWidth / ImageLength | sensor size (8000x5320 for the ILCE-7RM3) |
| BitsPerSample | 4 values (14 effective bits) |
| SamplesPerPixel | 4 |
| Compression | 1 |
| PhotometricInterpretation | 32892 (LinearRaw) |
| StripOffsets / StripByteCounts | one strip of width × height × 8 bytes |
| 0x7310 | black level per channel (R, G, G, B) |
| 0x7313 | white balance levels (R, G, G, B) |
| 50717 WhiteLevel, 50719/50720 DefaultCropOrigin/Size | DNG-style |

Samples are 16-bit words in the TIFF's byte order, four per pixel in disk order R, G, G, B.

## Mapping

`SonyArqFile.Sensor` keeps the four channels in disk order (LibRaw's array before its channel swap).
`ToRawImage` averages the two greens, subtracts the black levels, applies the 0x7313 white balance and
crops to the default crop — no demosaicing. The PixelShiftInfo (shot count, sequence) in the maker note
is not parsed.

## Detection

Content: a non-DNG TIFF with Make `SONY` and a raw directory as above, at priority 20 (before the
generic camera-raw and TIFF readers). Ordinary ARW files (one sample per pixel) are not claimed.

## Refused

- Non-Sony TIFFs, DNGs, raw directories without four uncompressed 9–16-bit samples per pixel or with a
  strip size other than width × height × 8.
- A strip running past the end of the file (checked before allocating).

## Unverified

- 16-shot composites (larger sensor sizes, same layout per LibRaw) — no sample.
- Sony's encrypted SR2 sub-IFD (colour matrix) is not decoded; colours use the renderer's defaults.

## Verification

A public ILCE-7RM3 4-shot ARQ (read locally from `ARQ_SAMPLES`, not committed): 8000x5320, black 512,
crop 8,8 7952x5304 (as ExifTool reports); the samples' SHA-256 equals LibRaw 0.22.3's raw array read
with `LIBRAW_RAWOPTIONS_ARQ_SKIP_CHANNEL_SWAP` (small harness against libraw). `unprocessed_raw`
refuses ARQ ("Only Bayer-pattern"), so it cannot serve as the oracle.
