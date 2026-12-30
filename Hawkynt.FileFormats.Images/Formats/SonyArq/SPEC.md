# Sony ARQ (pixel-shift multi-shot composite)

Issue #617. Sony's Imaging Edge merges a Pixel Shift Multi Shooting burst (4 or 16 exposures) into an
`.arq` file: an ARW-shaped TIFF whose raw directory holds four samples per pixel, so every pixel has
red, green, green and blue without interpolation. The managed registration reads captures.
The authoring profile below takes the physical burst or a four-channel composite and its source metadata.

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

- A camera-derived Imaging Edge 16-shot ARQ remains to be verified. Fresh 16-exposure composites were checked against an independent merger and LibRaw.
- Sony's encrypted SR2 sub-IFD (colour matrix) is not decoded; colours use the renderer's defaults.

## Verification

A public ILCE-7RM3 4-shot ARQ (read locally from `ARQ_SAMPLES`, not committed): 8000x5320, black 512,
crop 8,8 7952x5304 (as ExifTool reports); the samples' SHA-256 equals LibRaw 0.22.3's raw array read
with `LIBRAW_RAWOPTIONS_ARQ_SKIP_CHANNEL_SWAP` (small harness against libraw). `unprocessed_raw`
refuses ARQ ("Only Bayer-pattern"), so it cannot serve as the oracle.


## Four-channel authoring

Use a classic TIFF header. Sony's native profile is little-endian.
LibRaw also decodes the big-endian test profile. Put the Make and
Model in IFD0, with any supplied preview and its own raster parameters.
Link the uncompressed RGGB raw directory with SubIFDs (330). Set
SamplesPerPixel=4, four BitsPerSample values, Compression=1,
PhotometricInterpretation=32892 and PlanarConfiguration=1.
Use one full-height strip with exact byte count `width*height*8`.
Write four tightly packed unsigned 16-bit words for every photosite,
in the TIFF byte order, in R, G1, G2, B order. The verified profile
declares 14 significant bits in each word. The default RGBG publication
order of LibRaw is a reader API convention; keep the two greens in their
physical positions on disk.

Use width and height in the stored composite coordinate system.
For cropped native templates, preserve the unrotated sensor geometry,
active crop tags, white level, camera white balance and black levels.
Those values describe the stored four-channel samples. Proven native
metadata can be relocated with ordinary TIFF directory and value offsets.
Keep protected maker-note subdirectories as opaque original data and
retain any file-relative placement they require. Unknown native metadata
semantics and Imaging Edge's acceptance of a freshly authored file are
open. The new profile does not need to make up private camera data.

### Building a composite from exposures

[Sony's Pixel Shift documentation](https://support.d-imaging.sony.co.jp/app/imagingedge/en/instruction/1_2_about_psm.php)
describes four exposures with integer shifts and sixteen exposures with
integer and half-pixel shifts. The independent
[`make_arq` merger at revision 912069a8](https://github.com/agriggio/make_arq/tree/912069a8e6d3c6738cd76ba0fe6c62ed4d314fe3)
provides an observable alignment oracle for ordinary uncompressed Sony
RGGB bursts. Rung 2 applies to the GPL merger, used for behavior only.
LibRaw 0.22.3 supplies the compatible layer that verifies the ARQ samples.

Require correctly ordered inputs from the same burst, with the same
geometry, Bayer phase, sample domain and compatible camera settings.
For four inputs use a scale of 1 in each axis. For sixteen inputs use
a scale of 2. Within each consecutive group of four exposures, assign
these integer source-to-output shifts before scaling.

| Position in group | Column shift | Row shift |
| --- | ---: | ---: |
| 0 | 1 | 1 |
| 1 | 1 | 0 |
| 2 | 0 | 0 |
| 3 | 0 | 1 |

A sample at column x, row y goes to
`((x+columnShift)*scale+phaseX, (y+rowShift)*scale+phaseY)`.
For four exposures both phases are zero. For sixteen exposures the four
groups have phases (0,0), (1,0), (0,1), and (1,1) in order.
Choose the output channel by the source Bayer position, with index
`2*(y mod 2)+(x mod 2)`. Discard writes outside the stored dimensions.
The independently checked profile zero-initializes the remaining
edge slots and keeps the selected active crop inside the usable area.
It copies sample values directly and leaves the two green slots distinct.
Match an original producer's borders or motion-corrected photosites using
that producer's data. Sony's motion correction and other capture-specific
edge handling are outside the verified sample assembly.

### Acceptance vectors

Use 96 × 80 RGGB input planes with zero-based x, y and shot n. A
sample is `(512 + 97*n + 23*x + 31*y + (x*y) mod 37) mod 16384`.
Assemble one four-exposure 96 × 80 mosaic and one sixteen-exposure
192 × 160 mosaic. Both assemblies matched every slot from the independent
merger, including the boundary slots. Use Make `SONY`, Model
`ILCE-7RM3` or `ILCE-7RM4`, a 2 × 2 RGB preview with RGB triplet
(42,0,125), DateTime `2026:12:30 10:34:12`, black levels all 512,
white level 16383, and WB (2048,1024,1024,1536). The crop origin is
(2,2) and the crop size (92,76) multiplied by the chosen scale.
Independently authored files use 0x7310 and 0x7313 in the raw directory
for the test black levels and WB. The synthetic composite metadata
does not identify a real camera shot.

| Profile | TIFF SHA-256 | Little-endian raw word SHA-256 in disk order |
| --- | --- | --- |
| Four exposures, LE TIFF | `8fcb89f1c0b96780c9686914f64795a1365d662d158345d048a668e360b8a911` | `7d53136f16ba1692fb0823ca1875564133b5b3fb5e5ace8ce60e51238e7da1de` |
| Four exposures, BE TIFF | `6f6a4421d57aff6c061dd3b74d17935d74e0b288ccd0f2e6e4187c2f705bee90` | `7d53136f16ba1692fb0823ca1875564133b5b3fb5e5ace8ce60e51238e7da1de` |
| Sixteen exposures, LE TIFF | `72783078f86d02583a8d25a419ba952552f6048b2f753189203d222d4da58b97` | `9f284be0180c37c174f49d851c7bf719f69cba2016c3a8fddb0c0fb3dae8536f` |
| Sixteen exposures, BE TIFF | `527bd9809d8bbb28b8fe58bb1f85309e4de0ac43185457d5d085cdc8abc7c02a` | `9f284be0180c37c174f49d851c7bf719f69cba2016c3a8fddb0c0fb3dae8536f` |

LibRaw recovered every sample with its default swap of the last two
channels and reported the intended white balance in its own order.
Compare the uncropped `color4_image` to the stored geometry. LibRaw
applies a model-dependent 32-column visible-width adjustment to these
small synthetic files. The reported active dimensions therefore differ
from the declared crop for these fixtures. Normalize channel order
explicitly and use raw dimensions for the oracle comparison.
