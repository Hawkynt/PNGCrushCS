# DICOM Part 10 image files

Issue #702. Read and write. A DICOM file is a 128-byte preamble, `DICM`, the file meta group
(group 0002, always explicit VR little endian) and a data set in the transfer syntax the meta group
names. This reader parses the top level of the data set, walks over sequences, decodes the pixel
data of every frame to native form and keeps the Image Pixel module attributes.

## Sources

- Rung 3, normative: DICOM PS3.5 (data set encoding, chapter 7; transfer syntaxes, Annex A;
  encapsulation, A.4; deflate, A.5; RLE, Annex G), PS3.10 chapter 7 (file meta), PS3.3 C.7.6.3
  (Image Pixel module, photometric interpretations and their colour equations) and C.7.9.2
  (segmented palette tables), PS3.6 Table A-1 (UIDs, copied exactly).
- Rung 1 consulted, nothing converted: pydicom (MIT) `encaps.py` for the frame-splitting fallbacks
  and `processing.py` for the segmented-LUT expansion rounding (round half to even); DCMTK
  (BSD-3) `dcrleccd.cc` for the RLE segment order. The code follows the standard's text; there is
  no vendored or transliterated code, so no third-party notice.
- The 12-bit DCT inverse transform (`Jpeg/JpegWidePlanes.cs`) is the IJG islow transform for
  `BITS_IN_JSAMPLE == 12` (constants copied exactly); the IJG notice already beside the JPEG code
  covers it.
- Codecs are the repository's own: JPEG (baseline, extended, progressive, arithmetic, lossless),
  JPEG-LS, JPEG 2000 and HTJ2K.

## Data set

- Implicit VR little endian, explicit VR little and big endian, deflated explicit VR (raw deflate
  after the meta group). A file whose first data-set element uses the other VR encoding than its
  transfer syntax says is read the way it is written (pydicom does the same).
- Files without preamble or meta group: a data set that starts with group 0002 or 0008 at offset 0,
  or `DICM` at 0, is accepted; the transfer syntax then defaults by the first element's shape.
- Sequences and items of defined and undefined length are skipped, nested to depth 32; UN of
  undefined length is walked as implicit VR little endian (PS3.5 6.2.2).
- Kept: Rows, Columns, SamplesPerPixel, BitsAllocated, BitsStored, PixelRepresentation,
  PlanarConfiguration, PhotometricInterpretation, NumberOfFrames, WindowCenter/Width (first value),
  RescaleSlope/Intercept, the three Palette Color LUTs (plain or segmented: discrete, linear and
  indirect segments).

## Pixel data

`DicomFile.PixelData` is always native: little-endian, colour-by-pixel, full resolution, frames
back to back, each sample in BitsAllocated bits (1, 8, 16, 32; one-bit data stays packed, least
significant bit first). Stored values are kept bit for bit; `GetFrameSamples` masks to BitsStored
and sign-extends for PixelRepresentation 1.

| Transfer syntax | UID | Read | Write |
|---|---|---|---|
| Explicit VR LE | 1.2.840.10008.1.2.1 | ✅ | ✅ (default) |
| Implicit VR LE | 1.2.840.10008.1.2 | ✅ | ✅ |
| Explicit VR BE (retired) | 1.2.840.10008.1.2.2 | ✅ | ✅ |
| Deflated Explicit VR LE | 1.2.840.10008.1.2.1.99 | ✅ | ✅ |
| Encapsulated Uncompressed | 1.2.840.10008.1.2.1.98 | ✅ | ✅ |
| RLE Lossless | 1.2.840.10008.1.2.5 | ✅ | ✅ |
| JPEG Baseline | 1.2.840.10008.1.2.4.50 | ✅ | — |
| JPEG Extended (8/12-bit) | 1.2.840.10008.1.2.4.51 | ✅ | — |
| JPEG Lossless | 1.2.840.10008.1.2.4.57 | ✅ | — |
| JPEG Lossless SV1 | 1.2.840.10008.1.2.4.70 | ✅ | ✅ |
| JPEG-LS Lossless | 1.2.840.10008.1.2.4.80 | ✅ | ✅ |
| JPEG-LS Near-Lossless | 1.2.840.10008.1.2.4.81 | ✅ | — |
| JPEG 2000 Lossless | 1.2.840.10008.1.2.4.90 | ✅ | ✅ 8-bit unsigned |
| JPEG 2000 | 1.2.840.10008.1.2.4.91 | ✅ | — |
| HTJ2K Lossless | 1.2.840.10008.1.2.4.201 | ✅ | ✅ 8-bit unsigned |
| HTJ2K Lossless RPCL | 1.2.840.10008.1.2.4.202 | ✅ | — |
| HTJ2K | 1.2.840.10008.1.2.4.203 | ✅ | — |

- Encapsulated frames are found by the Extended Offset Table, then the Basic Offset Table, then
  one fragment a frame, then by splitting at fragments that start a codestream (JPEG SOI, J2K SOC,
  JP2 signature, RLE header).
- Native: big-endian OW (and 8-bit OW) is word-swapped before the frame is cut, so an odd-length
  frame keeps its last byte; PlanarConfiguration 1 is interleaved; native YBR_FULL_422 and
  YBR_PARTIAL_422 are upsampled to full resolution (YBR_FULL_422 then reads as YBR_FULL).
- JPEG DCT frames: YBR_* frames are converted to RGB (the photometric interpretation decides, not
  the JPEG markers, as with GDCM and pydicom); RGB frames are taken as decoded. Lossless JPEG and
  JPEG-LS never convert colour.
- JPEG 2000: the DC level shift is undone per component (unsigned) or the value clamped to its
  signed range; a frame with the multiple component transform (or labelled YBR_ICT / YBR_RCT)
  reads as RGB. A JP2 file embedded instead of a bare codestream is unwrapped.
- Writer: lossless syntaxes only. JPEG Lossless SV1 and JPEG-LS code the BitsStored-bit unsigned
  pattern (signed data included); the JPEG 2000 writers take 8-bit unsigned frames and write colour
  as YBR_RCT. YBR_FULL_422 / YBR_PARTIAL_* are refused (the data is held at full resolution).

## Conversion to RawImage

Frame 0 by default; every frame through `IMultiImageFileFormat`. Monochrome → Gray8 (≤ 8 bits) or
Gray16 scaled to the full range (signed values offset by half the range, MONOCHROME1 inverted);
colour → Rgb24 / Rgb48 (YBR_FULL and YBR_PARTIAL converted with the PS3.3 equations); PALETTE
COLOR → Indexed8 for up to 256 entries starting at 0, else Rgb24 / Rgb48. More than sixteen stored
bits are cut to sixteen. Neither the modality LUT (rescale) nor the VOI window is applied.

## Refused by name

- Transfer syntaxes: JPEG 2000 Part 2 multi-component (.4.92/.93), JPIP (.4.94/.95, .4.204/.205),
  MPEG-2/MPEG-4/HEVC (.4.100–.108), JPEG XL (.4.110–.112), Deflated Image Frame Compression
  (.8.1), RFC 2557 and SMPTE ST 2110 syntaxes, retired JPEG processes (.4.52–.4.66).
- Float and Double Float Pixel Data; encapsulated one-bit pixel data; photometric
  interpretations ARGB, CMYK, HSV and other retired ones; four samples a pixel.

## Size checks

Decoded pixels are refused before allocation when they exceed 2 GiB, or 4096 times the stored
compressed bytes (with a 64 MiB floor); native pixel data must hold every declared frame; a
deflated data set inflates to at most 1032 times its size.

## Verification

Reader: 262 DICOM files of pydicom's test files, pydicom-data and pylibjpeg-data (all MIT
repositories, used locally only) were decoded and compared sample for sample with pydicom 3.0 +
pylibjpeg 2 (libjpeg, openjpeg, RLE plugins) + python-gdcm 3: 222 exact, 6 within 2 (lossy
JPEG 2000 / HTJ2K and 12-bit extended JPEG rounding), 7 decoded where pydicom fails, 5 refused by
name (float pixel data, encapsulated one-bit data), 22 without an image in either.
Committed: ten files GDCM compressed from a synthetic pattern, with pydicom's decoded samples
(`DicomCodecFixtures.cs`), plus synthetic round trips of every writable syntax.

Not verified: HTJ2K RPCL (no sample), JPEG Lossless with predictors other than 1 beyond the
pylibjpeg-data set, files with an Extended Offset Table (no sample).
