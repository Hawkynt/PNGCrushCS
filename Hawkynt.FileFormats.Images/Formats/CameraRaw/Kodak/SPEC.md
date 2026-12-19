# Kodak raw sensor encodings (DCR, KDC, DCS TIFF)

Issue #610 — read-only, through `CameraRaw`. Kodak never published a codec specification. Sourcing
rung 1: LibRaw (LGPL-2.1 option of LGPL-2.1/CDDL) `src/decoders/kodak_decoders.cpp`,
`src/decoders/generic.cpp`, `src/metadata/{identify,tiff,kodak}.cpp`, `src/utils/curves.cpp`;
rawspeed's `KodakDecompressor`, `DcrDecoder`, `KdcDecoder` and `DcsDecoder` (LGPL-2.1+) were read as
a cross-check. ExifTool's Kodak tag tables (rung 4) name the private tags.

## Container

Every file is a classic TIFF (II or MM) whose IFD0 Make contains `KODAK` (`Kodak`, `KODAK`,
`Eastman Kodak Company`, `EASTMAN KODAK COMPANY`). Files with DNGVersion are left to the DNG reader.
The walk covers the IFD chain, SubIFDs (330), the EXIF IFD (34665) and Kodak's private IFD (33424
or 65024), bounded to 64 directories. Kodak IFD tags used: 0x090d linearisation table, 0xfa13/0xfa14
sensor width/height (height rounded up to even), and in the raw SubIFD 0xfd04 (data-offset table)
and 0xfd09 (2×2 CFA pattern).

## Choice of decoder (LibRaw order)

| Condition | Codec | Geometry / start |
| --- | --- | --- |
| model DC40 / DC50 | RADC (shared `KodakRadcDecoder`), 5 or 6 absolute bits from CompressedBitsPerPixel (243 → 6) | 768×512 at 1152 (DC40) / 19712 (DC50) |
| model DC120, CFA compression 7 | DC120 JPEG: byte-swapped baseline JPEG of 488 rows; G×2 on the diagonal, R and B pair sums | 848×976 at the CFA strip |
| model DC120, otherwise | 848-byte rows rotated by `row*mul[row&3]+add[row&3]` | 848×976 |
| CFA IFD, compression 65000 | 256-sample blocks: length nibbles (≤12) then LSB-first bits from big-endian 16-bit words, two interleaved predictors; a nibble >12 marks six raw 12-bit words per 8 samples | IFD |
| CFA IFD, compression 262 | 8-bit chessboard predictor, two fixed Huffman tables, strip table at the data start, 32 rows per strip | IFD |
| CFA IFD, compression 7 | ITU-T T.81 lossless JPEG (shared decoder) | IFD |
| CFA IFD, compression 1, 8 bits | one byte per sample | IFD |
| SubIFD with 0xfd04 (EasyShare, P series) | packed 12-bit, MSB first, no row padding | 0xfa13 × 0xfa14; start = u32@+16 + u32@+48 of 0xfd04, EasyShare models: 0x15000 or 0x17000 |
| 8-bit grey full-resolution IFD, model with `DCS` or NC2000 | one byte per sample; DCS4xx/EOSDCS/NC2000 crop 2 columns each side | IFD |
| only 65000 RGB (photometric 2) / YCbCr (6) IFDs | three-channel linear output | IFD |

The linearisation curve is the Kodak IFD's 0x090d table, else the TIFF GrayResponseCurve (291),
else the identity; a short table is extended with its last value and the white level is
`curve[0xfff]` (shorter tables) or the last entry, as LibRaw's `linear_table`. The curve is applied
to 65000, 65000 YCbCr, 262, lossless JPEG and 8-bit samples, as LibRaw does while decoding; RADC
uses its own fixed curve; DC120, DC120 JPEG, packed 12-bit and 65000 RGB samples are not curved.

## Output

`CameraRawSensor` at LibRaw `raw_image` level (no black subtraction, no scaling); CFA pattern from
33422/0xfd09 (default GRBG). Black levels and white balance are not read (rendering uses defaults).

## Refused by name

- Headerless C330/C603/"12MP" `.RAW` (LibRaw identifies them by file size only, no signature): not
  claimed; the generic preview path stays as it was.
- DCS200 / DC20 / DC25 / DCS Pro Back layouts without a sample here: not claimed (generic path).
- 65000 CFA with any other compression or photometric: generic path.
- Truncated payloads, geometry above 120 million samples, offsets outside the file: refused with
  `InvalidDataException` before allocating.

## Verification

Real files from raw.pixls.us compared sample for sample with LibRaw `unprocessed_raw -T`
(test `KodakSensorTests.RealKodakCorpus_MatchesLibRaw`, run with `CAMERA_RAW_CORPUS`). The 65000
RGB/YCbCr and 262 decoders are only covered by hand-built vectors: no sample whose sensor uses them
was found.
